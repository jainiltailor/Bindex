using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Bindex.Connectors.Rest;

/// <summary>One collection the API exposes, such as <c>/v1.0/users</c>.</summary>
/// <param name="Name">The source object name used in mappings.</param>
/// <param name="Path">Path (and query) relative to the base URL.</param>
/// <param name="ItemsPath">Dot path to the array of items in each response, for example <c>value</c> or <c>data.items</c>. Empty when the response is the array itself.</param>
/// <param name="Key">Fields that identify an item, for example <c>id</c>. Nested fields use dots.</param>
/// <param name="NextLinkPath">Dot path to the next page's URL, for example <c>@odata.nextLink</c> or <c>links.next</c>. Empty when the API returns one page.</param>
/// <param name="ForEach">Name of another object to fan out over: the path is requested once per row of that object,
/// with <c>{field}</c> placeholders filled from the row (for example <c>groups/{id}/members</c>).</param>
/// <param name="ParentFields">Fields of the fan-out row copied into each item as <c>parent.&lt;field&gt;</c> columns.</param>
public sealed record RestObject(
    string Name,
    string Path,
    string ItemsPath,
    IReadOnlyList<string> Key,
    string? NextLinkPath = null,
    string? ForEach = null,
    IReadOnlyList<string>? ParentFields = null);

/// <summary>Settings for a REST/JSON source. The bearer token is a secret and comes from configuration, never from here.</summary>
public sealed record RestConnectorOptions(
    Uri BaseUrl,
    IReadOnlyList<RestObject> Objects,
    string? BearerToken = null,
    int MaxPages = 10_000,
    bool AllowHttp = false,
    Func<CancellationToken, ValueTask<string?>>? TokenProvider = null);

/// <summary>
/// Read-only connector for JSON APIs. It only sends GET requests; follows next-page links only on the base URL's
/// own host and scheme, so a token is never sent anywhere else; and flattens nested objects into dotted column
/// names (<c>manager.id</c>). Arrays are returned as JSON text.
/// </summary>
public sealed class RestConnector : IConnector
{
    private const int DiscoverySample = 200;
    private readonly RestConnectorOptions _options;
    private readonly HttpClient _http;

    public RestConnector(RestConnectorOptions options, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(http);
        if (options.BaseUrl.Scheme != Uri.UriSchemeHttps && !(options.AllowHttp && options.BaseUrl.Scheme == Uri.UriSchemeHttp))
        {
            throw new ArgumentException("REST sources must use HTTPS (set allow_http only for local testing).", nameof(options));
        }

        if (options.Objects.Count == 0)
        {
            throw new ArgumentException("A REST source needs at least one object.", nameof(options));
        }

        _options = options;
        _http = http;
    }

    public string Kind => "rest";

    public async Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var first = _options.Objects[0];
            var (items, _) = await GetPageAsync(first, Resolve(first.Path), TimeSpan.FromSeconds(30), cancellationToken);
            return new ConnectionTestResult(true, $"Read {items.Count} item(s) from {first.Name}", watch.Elapsed);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or RestSourceException or JsonException)
        {
            return new ConnectionTestResult(false, ex.Message, watch.Elapsed);
        }
    }

    public async Task<SourceSchema> DiscoverSchemaAsync(CancellationToken cancellationToken)
    {
        var objects = new List<SourceObject>();
        foreach (var definition in _options.Objects)
        {
            var columns = new Dictionary<string, ColumnKind>(StringComparer.Ordinal);
            IReadOnlyList<JsonElement> items = [];
            if (definition.ForEach is null)
            {
                (items, _) = await GetPageAsync(definition, Resolve(definition.Path), TimeSpan.FromSeconds(30), cancellationToken);
            }
            else if (_options.Objects.FirstOrDefault(o => o.Name == definition.ForEach) is { } parent)
            {
                // Sample the fan-out through the first parent row; parent columns are always present.
                var (parents, _) = await GetPageAsync(parent, Resolve(parent.Path), TimeSpan.FromSeconds(30), cancellationToken);
                if (parents.Count > 0)
                {
                    var parentValues = Flatten(parents[0]).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                    (items, _) = await GetPageAsync(definition, Resolve(FillPlaceholders(definition.Path, parentValues, definition.Name)), TimeSpan.FromSeconds(30), cancellationToken);
                }

                foreach (var field in definition.ParentFields ?? [])
                {
                    columns[$"parent.{field}"] = ColumnKind.Text;
                }
            }

            foreach (var item in items.Take(DiscoverySample))
            {
                foreach (var (name, value) in Flatten(item))
                {
                    var kind = KindOf(value);
                    columns[name] = columns.TryGetValue(name, out var seen) ? Merge(seen, kind) : kind;
                }
            }

            foreach (var key in definition.Key.Where(k => !columns.ContainsKey(k)))
            {
                columns[key] = ColumnKind.Text;
            }

            var ordered = columns.Keys.OrderBy(k => definition.Key.Contains(k) ? 0 : 1).ThenBy(k => k, StringComparer.Ordinal).ToList();
            objects.Add(new SourceObject(
                new SourceObjectRef(null, definition.Name),
                [.. ordered.Select((name, i) => new SourceColumn(name, TypeName(columns[name]), !definition.Key.Contains(name), i + 1))],
                definition.Key,
                [],
                null));
        }

        return new SourceSchema(objects, DateTimeOffset.UtcNow);
    }

    public async IAsyncEnumerable<SourceRow> ExtractSnapshotAsync(
        SourceObjectRef source,
        ExtractOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        var definition = _options.Objects.FirstOrDefault(o => string.Equals(o.Name, source.Name, StringComparison.Ordinal))
            ?? throw new RestSourceException($"No REST object named '{source.Name}'.");
        var objectRef = new SourceObjectRef(null, definition.Name);

        if (definition.ForEach is null)
        {
            await foreach (var row in ReadPagesAsync(definition, objectRef, definition.Path, null, options, cancellationToken))
            {
                yield return row;
            }

            yield break;
        }

        var parent = _options.Objects.FirstOrDefault(o => string.Equals(o.Name, definition.ForEach, StringComparison.Ordinal))
            ?? throw new RestSourceException($"{definition.Name} fans out over '{definition.ForEach}', which is not an object of this source.");
        if (parent.ForEach is not null)
        {
            throw new RestSourceException($"{definition.Name} fans out over '{parent.Name}', which itself fans out; only one level is supported.");
        }

        await foreach (var parentRow in ReadPagesAsync(parent, new SourceObjectRef(null, parent.Name), parent.Path, null, options, cancellationToken))
        {
            var path = FillPlaceholders(definition.Path, parentRow.Values, definition.Name);
            var copied = (definition.ParentFields ?? []).ToDictionary(f => $"parent.{f}", f => parentRow.Values.GetValueOrDefault(f), StringComparer.Ordinal);
            await foreach (var row in ReadPagesAsync(definition, objectRef, path, copied, options, cancellationToken))
            {
                yield return row;
            }
        }
    }

    /// <summary>Replaces <c>{field}</c> in a path with the URL-escaped value from a fan-out row.</summary>
    public static string FillPlaceholders(string path, IReadOnlyDictionary<string, object?> values, string objectName)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(values);
        var result = new System.Text.StringBuilder();
        var i = 0;
        while (i < path.Length)
        {
            var open = path.IndexOf('{', i);
            if (open < 0)
            {
                result.Append(path, i, path.Length - i);
                break;
            }

            var close = path.IndexOf('}', open + 1);
            if (close < 0)
            {
                throw new RestSourceException($"The path of {objectName} has an unclosed '{{'.");
            }

            result.Append(path, i, open - i);
            var field = path[(open + 1)..close];
            var value = values.GetValueOrDefault(field);
            var text = value switch
            {
                null => throw new RestSourceException($"The path of {objectName} needs '{field}', which the fan-out row does not have."),
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? string.Empty,
            };
            result.Append(Uri.EscapeDataString(text));
            i = close + 1;
        }

        return result.ToString();
    }

    private async IAsyncEnumerable<SourceRow> ReadPagesAsync(
        RestObject definition,
        SourceObjectRef objectRef,
        string path,
        IReadOnlyDictionary<string, object?>? extra,
        ExtractOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Uri? next = Resolve(path);
        var pages = 0;
        while (next is not null)
        {
            if (++pages > _options.MaxPages)
            {
                throw new RestSourceException($"Stopped after {_options.MaxPages} pages of {definition.Name}; raise max_pages if this is expected.");
            }

            var (items, nextLink) = await GetPageAsync(definition, next, options.EffectiveTimeout, cancellationToken);
            foreach (var item in items)
            {
                var values = Flatten(item).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                foreach (var (column, value) in extra ?? new Dictionary<string, object?>())
                {
                    values[column] = value;
                }

                var key = definition.Key.ToDictionary(k => k, k => values.GetValueOrDefault(k), StringComparer.Ordinal);
                if (key.Values.Any(v => v is null))
                {
                    throw new RestSourceException($"An item in {definition.Name} has no value for key {string.Join(", ", definition.Key)}.");
                }

                yield return new SourceRow(objectRef, key, values);
            }

            next = nextLink is null ? null : Resolve(nextLink);
        }
    }

    private async Task<(IReadOnlyList<JsonElement> Items, string? NextLink)> GetPageAsync(
        RestObject definition, Uri url, TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutSource.CancelAfter(timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var token = _options.TokenProvider is null ? _options.BearerToken : await _options.TokenProvider(timeoutSource.Token);
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw new RestSourceException($"GET {url.AbsolutePath} answered HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeoutSource.Token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutSource.Token);
        var root = document.RootElement;
        var array = string.IsNullOrEmpty(definition.ItemsPath) ? root : Walk(root, definition.ItemsPath);
        if (array is not { ValueKind: JsonValueKind.Array } items)
        {
            throw new RestSourceException($"No array at '{definition.ItemsPath}' in the response from {url.AbsolutePath}.");
        }

        var list = items.EnumerateArray().Select(i => i.Clone()).ToList();
        string? nextLink = null;
        if (!string.IsNullOrEmpty(definition.NextLinkPath) && Walk(root, definition.NextLinkPath) is { ValueKind: JsonValueKind.String } link)
        {
            nextLink = link.GetString();
        }

        return (list, string.IsNullOrWhiteSpace(nextLink) ? null : nextLink);
    }

    /// <summary>Resolves a path or next link against the base URL and refuses anything on another host or scheme.</summary>
    private Uri Resolve(string pathOrUrl)
    {
        var baseUrl = _options.BaseUrl.AbsoluteUri.EndsWith('/') ? _options.BaseUrl : new Uri(_options.BaseUrl.AbsoluteUri + "/");
        var url = Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https"
            ? absolute
            : new Uri(baseUrl, pathOrUrl.TrimStart('/'));
        if (!string.Equals(url.Host, baseUrl.Host, StringComparison.OrdinalIgnoreCase) || url.Scheme != baseUrl.Scheme || url.Port != baseUrl.Port)
        {
            throw new RestSourceException($"Refusing to follow a link to {url.Scheme}://{url.Authority}: it is not the source's own host.");
        }

        return url;
    }

    private static JsonElement? Walk(JsonElement root, string path)
    {
        // A key containing dots (such as "@odata.nextLink") is tried whole first.
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(path, out var direct))
        {
            return direct;
        }

        var current = root;
        foreach (var part in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
            {
                return null;
            }
        }

        return current;
    }

    /// <summary>Nested objects become dotted names; arrays become JSON text; numbers become long or decimal.</summary>
    public static IEnumerable<(string Name, object? Value)> Flatten(JsonElement item, string prefix = "")
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            yield return (prefix.Length == 0 ? "value" : prefix, Scalar(item));
            yield break;
        }

        foreach (var property in item.EnumerateObject())
        {
            var name = prefix.Length == 0 ? property.Name : $"{prefix}.{property.Name}";
            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var nested in Flatten(property.Value, name))
                {
                    yield return nested;
                }
            }
            else
            {
                yield return (name, Scalar(property.Value));
            }
        }
    }

    private static object? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.TryGetInt64(out var whole) ? whole : value.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => value.GetRawText(),
    };

    private enum ColumnKind { Unknown, Boolean, Integer, Decimal, Text }

    private static ColumnKind KindOf(object? value) => value switch
    {
        null => ColumnKind.Unknown,
        bool => ColumnKind.Boolean,
        long => ColumnKind.Integer,
        decimal => ColumnKind.Decimal,
        _ => ColumnKind.Text,
    };

    private static ColumnKind Merge(ColumnKind a, ColumnKind b) => (a, b) switch
    {
        _ when a == b => a,
        (ColumnKind.Unknown, _) => b,
        (_, ColumnKind.Unknown) => a,
        (ColumnKind.Integer, ColumnKind.Decimal) or (ColumnKind.Decimal, ColumnKind.Integer) => ColumnKind.Decimal,
        _ => ColumnKind.Text,
    };

    private static string TypeName(ColumnKind kind) => kind switch
    {
        ColumnKind.Boolean => "boolean",
        ColumnKind.Integer => "bigint",
        ColumnKind.Decimal => "decimal",
        _ => "text",
    };
}

/// <summary>A REST source answered in a way Bindex cannot use.</summary>
public sealed class RestSourceException : Exception
{
    public RestSourceException()
    {
    }

    public RestSourceException(string message)
        : base(message)
    {
    }

    public RestSourceException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

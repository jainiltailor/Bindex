using System.Text.Json;

namespace Bindex.Connectors.Rest;

/// <summary>
/// Gets and caches an OAuth 2.0 access token with the client credentials grant, for read-only API sources.
/// The secret is only ever sent to the token endpoint; the token is renewed a minute before it expires.
/// </summary>
public sealed class ClientCredentialsToken
{
    private static readonly TimeSpan RenewEarly = TimeSpan.FromMinutes(1);
    private readonly Uri _tokenEndpoint;
    private readonly string _clientId;
    private readonly string _clientSecret;
    private readonly string _scope;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private string? _token;
    private DateTimeOffset _expiresAt;

    public ClientCredentialsToken(Uri tokenEndpoint, string clientId, string clientSecret, string scope, HttpClient http, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(tokenEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSecret);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(http);
        if (tokenEndpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("The token endpoint must use HTTPS.", nameof(tokenEndpoint));
        }

        _tokenEndpoint = tokenEndpoint;
        _clientId = clientId;
        _clientSecret = clientSecret;
        _scope = scope;
        _http = http;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>A valid access token, from the cache when it has more than a minute left.</summary>
    public async ValueTask<string?> GetAsync(CancellationToken cancellationToken)
    {
        if (_token is not null && _time.GetUtcNow() < _expiresAt - RenewEarly)
        {
            return _token;
        }

        // A connector reads one page at a time, so two refreshes at once are rare and harmless.
        using var request = new HttpRequestMessage(HttpMethod.Post, _tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = _clientId,
                ["client_secret"] = _clientSecret,
                ["scope"] = _scope,
            }),
        };
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new RestSourceException($"The token endpoint answered HTTP {(int)response.StatusCode}: {Describe(body)}");
        }

        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (!root.TryGetProperty("access_token", out var token) || token.GetString() is not { Length: > 0 } value)
        {
            throw new RestSourceException("The token endpoint did not return an access_token.");
        }

        var lifetime = root.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? seconds : 3600;
        _token = value;
        _expiresAt = _time.GetUtcNow().AddSeconds(lifetime);
        return _token;
    }

    /// <summary>The provider's error code and description, never the request (which holds the secret).</summary>
    private static string Describe(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var error = json.RootElement.TryGetProperty("error", out var e) ? e.GetString() : null;
            var description = json.RootElement.TryGetProperty("error_description", out var d) ? d.GetString() : null;
            var text = string.Join(": ", new[] { error, description }.Where(t => !string.IsNullOrWhiteSpace(t)));
            return text.Length > 300 ? text[..300] : text;
        }
        catch (JsonException)
        {
            return "no details";
        }
    }
}

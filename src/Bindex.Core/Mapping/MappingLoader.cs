using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bindex.Connectors;
using Bindex.Core.Expressions;
using Bindex.Core.Model;
using Json.Schema;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Bindex.Core.Mapping;

/// <summary>A problem found in a mapping file. <see cref="Path"/> points at the rule, for example "entities[0].key".</summary>
public sealed record MappingError(string Path, string Message)
{
    public override string ToString() => $"{Path}: {Message}";
}

/// <summary>The outcome of loading a mapping: either a compiled mapping or the list of errors.</summary>
public sealed record MappingLoadResult(CompiledMapping? Mapping, IReadOnlyList<MappingError> Errors)
{
    public bool Succeeded => Mapping is not null && Errors.Count == 0;
}

/// <summary>
/// Loads a YAML mapping in three passes: structure (JSON Schema), expressions (parse every one),
/// and, when a discovered schema is supplied, references (every object and column must exist).
/// </summary>
public static class MappingLoader
{
    private static readonly Lazy<JsonSchema> Schema = new(LoadSchema);

    private static readonly IDeserializer Yaml = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    private static readonly IDeserializer YamlUntyped = new DeserializerBuilder().Build();

    public static MappingLoadResult Load(string yaml, SourceSchema? sourceSchema = null)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        var errors = new List<MappingError>();

        // 1. Structure.
        JsonNode? json;
        try
        {
            json = ToJson(YamlUntyped.Deserialize<object?>(yaml));
        }
        catch (YamlException ex)
        {
            return Failed(new MappingError($"line {ex.Start.Line}", $"Invalid YAML: {ex.Message}"));
        }

        if (json is null)
        {
            return Failed(new MappingError("$", "The mapping file is empty."));
        }

        using (var document = JsonDocument.Parse(json.ToJsonString()))
        {
            var result = Schema.Value.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (!result.IsValid)
            {
                foreach (var detail in result.Details ?? [])
                {
                    foreach (var (_, message) in detail.Errors ?? new Dictionary<string, string>())
                    {
                        errors.Add(new MappingError(PathFromPointer(detail.InstanceLocation.ToString()), message));
                    }
                }

                return Failed([.. errors.Distinct()]);
            }
        }

        var doc = Yaml.Deserialize<MappingDocument>(yaml);

        // 2. Expressions.
        var compiled = Compile(doc, errors);

        // 3. References against the discovered source schema.
        if (sourceSchema is not null && compiled is not null)
        {
            CheckReferences(compiled, sourceSchema, errors);
        }

        return errors.Count == 0 ? new MappingLoadResult(compiled, []) : new MappingLoadResult(null, errors);

        static MappingLoadResult Failed(params MappingError[] e) => new(null, e);
    }

    private static CompiledMapping? Compile(MappingDocument doc, List<MappingError> errors)
    {
        var entities = new List<CompiledEntityRule>();
        for (var i = 0; i < doc.Entities.Count; i++)
        {
            var rule = doc.Entities[i];
            var path = $"entities[{i}]";
            entities.Add(new CompiledEntityRule(
                path,
                Enum.Parse<EntityType>(rule.Type),
                ParseObject(rule.From),
                Parse(rule.Key, $"{path}.key", errors)!,
                ParseMap(rule.Match, $"{path}.match", errors),
                Parse(rule.DisplayName, $"{path}.display_name", errors),
                Parse(rule.Status, $"{path}.status", errors),
                ParseMap(rule.Attributes, $"{path}.attributes", errors),
                Parse(rule.Where, $"{path}.where", errors)));
        }

        var relationships = new List<CompiledRelationshipRule>();
        for (var i = 0; i < doc.Relationships.Count; i++)
        {
            var rule = doc.Relationships[i];
            var path = $"relationships[{i}]";
            relationships.Add(new CompiledRelationshipRule(
                path,
                rule.Type,
                ParseObject(rule.FromObject),
                ParseEndpoint(rule.From, $"{path}.from", errors),
                ParseEndpoint(rule.To, $"{path}.to", errors),
                ParseMap(rule.Properties, $"{path}.properties", errors),
                Parse(rule.Where, $"{path}.where", errors)));
        }

        var grants = new List<CompiledGrantRule>();
        for (var i = 0; i < doc.Grants.Count; i++)
        {
            var rule = doc.Grants[i];
            var path = $"grants[{i}]";
            grants.Add(new CompiledGrantRule(
                path,
                ParseObject(rule.FromObject),
                ParseEndpoint(rule.Principal, $"{path}.principal", errors),
                Parse(rule.Privilege, $"{path}.privilege", errors)!,
                ParseEndpoint(rule.Resource, $"{path}.resource", errors),
                Parse(rule.Scope, $"{path}.scope", errors),
                Parse(rule.Where, $"{path}.where", errors)));
        }

        var activity = new List<CompiledActivityRule>();
        for (var i = 0; i < doc.Activity.Count; i++)
        {
            var rule = doc.Activity[i];
            var path = $"activity[{i}]";
            activity.Add(new CompiledActivityRule(
                path,
                ParseObject(rule.FromObject),
                Parse(rule.Key, $"{path}.key", errors)!,
                Parse(rule.OccurredAt, $"{path}.occurred_at", errors)!,
                Parse(rule.EventType, $"{path}.event_type", errors)!,
                ParseEndpoint(rule.Actor, $"{path}.actor", errors),
                rule.Target is null ? null : ParseEndpoint(rule.Target, $"{path}.target", errors),
                ParseMap(rule.Details, $"{path}.details", errors),
                Parse(rule.Where, $"{path}.where", errors)));
        }

        return errors.Count == 0 ? new CompiledMapping(doc.Source, entities, relationships, grants, activity) : null;
    }

    private static void CheckReferences(CompiledMapping mapping, SourceSchema schema, List<MappingError> errors)
    {
        var objects = schema.Objects.ToDictionary(o => o.Ref.ToString(), StringComparer.OrdinalIgnoreCase);

        void Check(string path, SourceObjectRef from, IEnumerable<Expression?> expressions)
        {
            if (!objects.TryGetValue(from.ToString(), out var target))
            {
                errors.Add(new MappingError(path, $"Source object '{from}' does not exist. Known objects: {string.Join(", ", objects.Keys.Order(StringComparer.Ordinal))}."));
                return;
            }

            var columns = target.Columns.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = expressions.Where(e => e is not null)
                .SelectMany(e => e!.Columns)
                .Where(c => !columns.Contains(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var column in missing)
            {
                errors.Add(new MappingError(path, $"Column '{column}' does not exist in '{from}'."));
            }
        }

        foreach (var e in mapping.Entities)
        {
            Check(e.Path, e.From, [e.Key, e.DisplayName, e.Status, e.Where, .. e.Match.Values, .. e.Attributes.Values]);
        }

        foreach (var r in mapping.Relationships)
        {
            Check(r.Path, r.FromObject, [r.From.Value, r.To.Value, r.Where, .. r.Properties.Values]);
        }

        foreach (var g in mapping.Grants)
        {
            Check(g.Path, g.FromObject, [g.Principal.Value, g.Resource.Value, g.Privilege, g.Scope, g.Where]);
        }

        foreach (var a in mapping.ActivityRules)
        {
            Check(a.Path, a.FromObject, [a.Key, a.OccurredAt, a.EventType, a.Actor.Value, a.Target?.Value, a.Where, .. a.Details.Values]);
        }
    }

    private static Expression? Parse(string? text, string path, List<MappingError> errors)
    {
        if (text is null)
        {
            return null;
        }

        try
        {
            return Expression.Parse(text);
        }
        catch (ExpressionException ex)
        {
            errors.Add(new MappingError(path, ex.Message));
            return null;
        }
    }

    private static Dictionary<string, Expression> ParseMap(Dictionary<string, string>? map, string path, List<MappingError> errors)
    {
        var result = new Dictionary<string, Expression>(StringComparer.Ordinal);
        foreach (var (name, text) in map ?? [])
        {
            if (Parse(text, $"{path}.{name}", errors) is { } expression)
            {
                result[name] = expression;
            }
        }

        return result;
    }

    private static CompiledEndpoint ParseEndpoint(EndpointRule rule, string path, List<MappingError> errors)
    {
        var type = Enum.Parse<EntityType>(rule.Type);
        if (rule.Key is not null)
        {
            return new CompiledEndpoint(type, null, Parse(rule.Key, $"{path}.key", errors)!);
        }

        var (name, text) = rule.Match!.Single();
        return new CompiledEndpoint(type, name, Parse(text, $"{path}.match.{name}", errors)!);
    }

    /// <summary>"cam.Cameras" becomes schema "cam" and name "Cameras"; "hr_export" has no schema.</summary>
    public static SourceObjectRef ParseObject(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? new SourceObjectRef(null, text) : new SourceObjectRef(text[..dot], text[(dot + 1)..]);
    }

    private static string PathFromPointer(string pointer)
    {
        if (string.IsNullOrEmpty(pointer) || pointer == "#" || pointer == "/")
        {
            return "$";
        }

        var parts = pointer.TrimStart('#').Trim('/').Split('/');
        var path = new System.Text.StringBuilder();
        foreach (var part in parts)
        {
            if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                path.Append(CultureInfo.InvariantCulture, $"[{index}]");
            }
            else
            {
                if (path.Length > 0)
                {
                    path.Append('.');
                }

                path.Append(part);
            }
        }

        return path.ToString();
    }

    private static JsonNode? ToJson(object? value) => value switch
    {
        null => null,
        IDictionary<object, object?> map => new JsonObject(map.Select(kv =>
            KeyValuePair.Create(Convert.ToString(kv.Key, CultureInfo.InvariantCulture)!, ToJson(kv.Value)))),
        IList<object?> list => new JsonArray([.. list.Select(ToJson)]),
        string s when int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && s == n.ToString(CultureInfo.InvariantCulture) => JsonValue.Create(n),
        _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture)),
    };

    private static JsonSchema LoadSchema()
    {
        using var stream = typeof(MappingLoader).Assembly.GetManifestResourceStream("Bindex.Core.Mapping.mapping.schema.json")
            ?? throw new InvalidOperationException("The mapping JSON Schema resource is missing.");
        using var reader = new StreamReader(stream);
        return JsonSchema.FromText(reader.ReadToEnd());
    }
}

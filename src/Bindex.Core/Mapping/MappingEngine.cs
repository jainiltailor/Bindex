using Bindex.Connectors;
using Bindex.Core.Expressions;
using Bindex.Core.Model;

namespace Bindex.Core.Mapping;

public sealed record CompiledEntityRule(
    string Path,
    EntityType Type,
    SourceObjectRef From,
    Expression Key,
    IReadOnlyDictionary<string, Expression> Match,
    Expression? DisplayName,
    Expression? Status,
    IReadOnlyDictionary<string, Expression> Attributes,
    Expression? Where);

/// <summary>An endpoint found by canonical key (<see cref="MatchName"/> null) or by a named match key.</summary>
public sealed record CompiledEndpoint(EntityType Type, string? MatchName, Expression Value);

public sealed record CompiledRelationshipRule(
    string Path,
    string Type,
    SourceObjectRef FromObject,
    CompiledEndpoint From,
    CompiledEndpoint To,
    IReadOnlyDictionary<string, Expression> Properties,
    Expression? Where);

public sealed record CompiledGrantRule(
    string Path,
    SourceObjectRef FromObject,
    CompiledEndpoint Principal,
    Expression Privilege,
    CompiledEndpoint Resource,
    Expression? Scope,
    Expression? Where);

public sealed record CompiledActivityRule(
    string Path,
    SourceObjectRef FromObject,
    Expression Key,
    Expression OccurredAt,
    Expression EventType,
    CompiledEndpoint Actor,
    CompiledEndpoint? Target,
    IReadOnlyDictionary<string, Expression> Details,
    Expression? Where);

/// <summary>A validated mapping, ready to apply to source rows.</summary>
public sealed record CompiledMapping(
    string Source,
    IReadOnlyList<CompiledEntityRule> Entities,
    IReadOnlyList<CompiledRelationshipRule> Relationships,
    IReadOnlyList<CompiledGrantRule> Grants,
    IReadOnlyList<CompiledActivityRule>? Activity = null)
{
    public IReadOnlyList<CompiledActivityRule> ActivityRules => Activity ?? [];

    /// <summary>Every source object any rule reads.</summary>
    public IReadOnlySet<SourceObjectRef> Objects =>
        Entities.Select(e => e.From)
            .Concat(Relationships.Select(r => r.FromObject))
            .Concat(Grants.Select(g => g.FromObject))
            .Concat(ActivityRules.Select(a => a.FromObject))
            .ToHashSet();
}

/// <summary>Where a mapped fact came from: one row of one source object.</summary>
public sealed record SourceRowRef(string Source, SourceObjectRef SourceObject, string RowKey);

/// <summary>A canonical entity produced from one row, with its normalised keys and attributes.</summary>
public sealed record MappedEntity(
    EntityType Type,
    string Key,
    IReadOnlyDictionary<string, string> MatchKeys,
    string DisplayName,
    string? Status,
    IReadOnlyDictionary<string, string?> Attributes,
    SourceRowRef Origin);

/// <summary>A reference to an entity by canonical key or by a named match key, still to be resolved.</summary>
public sealed record EndpointValue(EntityType Type, string? MatchName, string Value)
{
    public override string ToString() => MatchName is null ? $"{Type}:{Value}" : $"{Type}[{MatchName}]:{Value}";
}

public sealed record MappedRelationship(
    string Type,
    EndpointValue From,
    EndpointValue To,
    IReadOnlyDictionary<string, string?> Properties,
    SourceRowRef Origin);

public sealed record MappedGrant(
    EndpointValue Principal,
    string Privilege,
    EndpointValue Resource,
    string? Scope,
    SourceRowRef Origin);

/// <summary>One event from a source's own activity log, such as a sign-in to a device, still to be resolved.</summary>
public sealed record MappedActivity(
    string EventKey,
    DateTimeOffset OccurredAt,
    string EventType,
    EndpointValue Actor,
    EndpointValue? Target,
    IReadOnlyDictionary<string, string?> Details,
    SourceRowRef Origin);

/// <summary>A row a rule could not map, and why. Issues are reported, never thrown.</summary>
public sealed record MappingIssue(string RulePath, SourceRowRef Origin, string Message);

/// <summary>Everything one row produced.</summary>
public sealed record MappingOutput(
    IReadOnlyList<MappedEntity> Entities,
    IReadOnlyList<MappedRelationship> Relationships,
    IReadOnlyList<MappedGrant> Grants,
    IReadOnlyList<MappingIssue> Issues,
    IReadOnlyList<MappedActivity>? Activities = null)
{
    public IReadOnlyList<MappedActivity> AllActivities => Activities ?? [];
}

/// <summary>
/// Applies a compiled mapping to source rows. Pure and deterministic: the same row and mapping always
/// produce the same output, which makes mappings easy to preview and to test.
/// </summary>
public static class MappingEngine
{
    public static MappingOutput Apply(CompiledMapping mapping, SourceRow row)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(row);

        var origin = new SourceRowRef(mapping.Source, row.Source, RowKey(row));
        var entities = new List<MappedEntity>();
        var relationships = new List<MappedRelationship>();
        var grants = new List<MappedGrant>();
        var issues = new List<MappingIssue>();
        var values = row.Values;

        foreach (var rule in mapping.Entities.Where(r => SameObject(r.From, row.Source)))
        {
            Try(rule.Path, () =>
            {
                if (!Passes(rule.Where, values))
                {
                    return;
                }

                var key = NonBlank(rule.Key.EvaluateText(values));
                if (key is null)
                {
                    issues.Add(new MappingIssue(rule.Path, origin, $"Key '{rule.Key}' is empty for this row."));
                    return;
                }

                var matchKeys = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (name, expression) in rule.Match)
                {
                    if (NonBlank(expression.EvaluateText(values)) is { } value)
                    {
                        matchKeys[name] = value;
                    }
                }

                entities.Add(new MappedEntity(
                    rule.Type,
                    key,
                    matchKeys,
                    NonBlank(rule.DisplayName?.EvaluateText(values)) ?? key,
                    NonBlank(rule.Status?.EvaluateText(values)),
                    rule.Attributes.ToDictionary(a => a.Key, a => rule.Attributes[a.Key].EvaluateText(values), StringComparer.Ordinal),
                    origin));
            });
        }

        foreach (var rule in mapping.Relationships.Where(r => SameObject(r.FromObject, row.Source)))
        {
            Try(rule.Path, () =>
            {
                if (!Passes(rule.Where, values))
                {
                    return;
                }

                var from = Endpoint(rule.From, values);
                var to = Endpoint(rule.To, values);
                if (from is null || to is null)
                {
                    return; // an absent end (no operator, no model) simply means no relationship
                }

                relationships.Add(new MappedRelationship(
                    rule.Type, from, to,
                    rule.Properties.ToDictionary(p => p.Key, p => p.Value.EvaluateText(values), StringComparer.Ordinal),
                    origin));
            });
        }

        foreach (var rule in mapping.Grants.Where(r => SameObject(r.FromObject, row.Source)))
        {
            Try(rule.Path, () =>
            {
                if (!Passes(rule.Where, values))
                {
                    return;
                }

                var principal = Endpoint(rule.Principal, values);
                var resource = Endpoint(rule.Resource, values);
                var privilege = NonBlank(rule.Privilege.EvaluateText(values));
                if (principal is null || resource is null || privilege is null)
                {
                    issues.Add(new MappingIssue(rule.Path, origin, "Grant has an empty principal, resource or privilege."));
                    return;
                }

                grants.Add(new MappedGrant(principal, privilege, resource, NonBlank(rule.Scope?.EvaluateText(values)), origin));
            });
        }

        var activities = new List<MappedActivity>();
        foreach (var rule in mapping.ActivityRules.Where(r => SameObject(r.FromObject, row.Source)))
        {
            Try(rule.Path, () =>
            {
                if (!Passes(rule.Where, values))
                {
                    return;
                }

                var key = NonBlank(rule.Key.EvaluateText(values));
                var type = NonBlank(rule.EventType.EvaluateText(values));
                var actor = Endpoint(rule.Actor, values);
                var occurred = rule.OccurredAt.Evaluate(values);
                if (key is null || type is null || actor is null || ToTime(occurred) is not { } at)
                {
                    issues.Add(new MappingIssue(rule.Path, origin, "Activity row has an empty key, event type, actor or time."));
                    return;
                }

                activities.Add(new MappedActivity(
                    key, at, type, actor, rule.Target is null ? null : Endpoint(rule.Target, values),
                    rule.Details.ToDictionary(d => d.Key, d => d.Value.EvaluateText(values), StringComparer.Ordinal),
                    origin with { RowKey = key }));
            });
        }

        return new MappingOutput(entities, relationships, grants, issues, activities);

        void Try(string path, Action action)
        {
            try
            {
                action();
            }
            catch (ExpressionException ex)
            {
                issues.Add(new MappingIssue(path, origin, ex.Message));
            }
        }
    }

    /// <summary>Applies a mapping to a stream of rows and gathers everything.</summary>
    public static async Task<MappingOutput> ApplyAllAsync(CompiledMapping mapping, IAsyncEnumerable<SourceRow> rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var entities = new List<MappedEntity>();
        var relationships = new List<MappedRelationship>();
        var grants = new List<MappedGrant>();
        var issues = new List<MappingIssue>();
        var activities = new List<MappedActivity>();

        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            var output = Apply(mapping, row);
            entities.AddRange(output.Entities);
            relationships.AddRange(output.Relationships);
            grants.AddRange(output.Grants);
            issues.AddRange(output.Issues);
            activities.AddRange(output.AllActivities);
        }

        return new MappingOutput(entities, relationships, grants, issues, activities);
    }

    private static EndpointValue? Endpoint(CompiledEndpoint endpoint, IReadOnlyDictionary<string, object?> values) =>
        NonBlank(endpoint.Value.EvaluateText(values)) is { } value ? new EndpointValue(endpoint.Type, endpoint.MatchName, value) : null;

    private static bool Passes(Expression? where, IReadOnlyDictionary<string, object?> values) =>
        where is null || Values.Truthy(where.Evaluate(values));

    /// <summary>Source times without an offset are taken as UTC.</summary>
    private static DateTimeOffset? ToTime(object? value) => value switch
    {
        DateTimeOffset offset => offset.ToUniversalTime(),
        DateTime time => new DateTimeOffset(DateTime.SpecifyKind(time, time.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : time.Kind)).ToUniversalTime(),
        string text when DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed) => parsed,
        _ => null,
    };

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool SameObject(SourceObjectRef rule, SourceObjectRef row) =>
        string.Equals(rule.Name, row.Name, StringComparison.OrdinalIgnoreCase)
        && (rule.Schema is null || string.Equals(rule.Schema, row.Schema, StringComparison.OrdinalIgnoreCase));

    private static string RowKey(SourceRow row) =>
        row.Key.Count == 0
            ? string.Join("|", row.Values.Values.Select(Values.ToText))
            : string.Join("|", row.Key.Values.Select(Values.ToText));
}

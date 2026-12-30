using Bindex.Core.Mapping;
using Bindex.Core.Model;

namespace Bindex.Core.Resolution;

/// <summary>How to choose between sources when they disagree about the same entity.</summary>
public sealed record SurvivorshipPolicy
{
    /// <summary>Sources in order of trust, most trusted first. Unlisted sources come after, in name order.</summary>
    public IReadOnlyList<string> SourcePriority { get; init; } = [];

    /// <summary>
    /// Status values that mark the row to prefer when one source holds several rows for the same entity
    /// (for example a live registration and an old one). Compared case-insensitively.
    /// </summary>
    public IReadOnlyList<string> PreferredStatuses { get; init; } = ["active"];

    public static SurvivorshipPolicy Default { get; } = new();
}

/// <summary>One real-world entity after merging every source record that describes it.</summary>
public sealed record ResolvedEntity(
    EntityType Type,
    string Key,
    string DisplayName,
    string? Status,
    IReadOnlyDictionary<string, string?> Attributes,
    IReadOnlyDictionary<string, IReadOnlySet<string>> MatchKeys,
    IReadOnlyList<SourceRowRef> Origins,
    SourceRowRef PrimaryOrigin);

/// <summary>A match key value claimed by more than one entity: it cannot identify anything and needs review.</summary>
public sealed record MatchConflict(EntityType Type, string MatchName, string Value, IReadOnlyList<string> Keys)
{
    public override string ToString() => $"{Type} {MatchName} '{Value}' is claimed by {string.Join(", ", Keys)}";
}

public sealed record IdentityResolution(
    IReadOnlyList<ResolvedEntity> Entities,
    IReadOnlyList<MatchConflict> Conflicts)
{
    public ResolvedEntity? Find(EntityType type, string key) =>
        Entities.FirstOrDefault(e => e.Type == type && string.Equals(e.Key, key, StringComparison.Ordinal));
}

/// <summary>
/// Merges mapped records into canonical entities. Records are the same entity only when they share a
/// canonical key (already normalised by the mapping); nothing is ever merged on similarity. Match keys
/// are collected so other sources can refer to the entity, and any match value claimed by two entities
/// is reported as a conflict instead of being used.
/// </summary>
public static class IdentityResolver
{
    public static IdentityResolution Resolve(IEnumerable<MappedEntity> records, SurvivorshipPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        policy ??= SurvivorshipPolicy.Default;

        var entities = records
            .GroupBy(r => (r.Type, r.Key))
            .Select(g => Merge(g.Key.Type, g.Key.Key, [.. g], policy))
            .OrderBy(e => e.Type)
            .ThenBy(e => e.Key, StringComparer.Ordinal)
            .ToList();

        var conflicts = entities
            .SelectMany(e => e.MatchKeys.SelectMany(m => m.Value.Select(v => (e.Type, Name: m.Key, Value: v, e.Key))))
            .GroupBy(x => (x.Type, x.Name, x.Value))
            .Where(g => g.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => new MatchConflict(g.Key.Type, g.Key.Name, g.Key.Value,
                [.. g.Select(x => x.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]))
            .OrderBy(c => c.Type).ThenBy(c => c.MatchName, StringComparer.Ordinal).ThenBy(c => c.Value, StringComparer.Ordinal)
            .ToList();

        return new IdentityResolution(entities, conflicts);
    }

    private static ResolvedEntity Merge(EntityType type, string key, List<MappedEntity> records, SurvivorshipPolicy policy)
    {
        // Order: most trusted source first; within a source, preferred statuses first; then input order.
        var ordered = records
            .Select((r, index) => (Record: r, Index: index))
            .OrderBy(x => SourceRank(x.Record.Origin.Source, policy))
            .ThenBy(x => x.Record.Origin.Source, StringComparer.Ordinal)
            .ThenBy(x => IsPreferred(x.Record.Status, policy) ? 0 : 1)
            .ThenBy(x => x.Index)
            .Select(x => x.Record)
            .ToList();

        var primary = ordered[0];

        var attributes = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var record in ordered)
        {
            foreach (var (name, value) in record.Attributes)
            {
                // A blank value from a more trusted source does not hide a real value from a less trusted one.
                if (!attributes.TryGetValue(name, out var existing)
                    || (string.IsNullOrWhiteSpace(existing) && !string.IsNullOrWhiteSpace(value)))
                {
                    attributes[name] = value;
                }
            }
        }

        var matchKeys = ordered
            .SelectMany(r => r.MatchKeys)
            .GroupBy(m => m.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(m => m.Value).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        return new ResolvedEntity(
            type,
            key,
            ordered.Select(r => r.DisplayName).FirstOrDefault(n => !string.Equals(n, key, StringComparison.Ordinal)) ?? primary.DisplayName,
            ordered.Select(r => r.Status).FirstOrDefault(s => s is not null),
            attributes,
            matchKeys,
            [.. records.Select(r => r.Origin).Distinct()],
            primary.Origin);
    }

    private static int SourceRank(string source, SurvivorshipPolicy policy)
    {
        for (var i = 0; i < policy.SourcePriority.Count; i++)
        {
            if (string.Equals(policy.SourcePriority[i], source, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return policy.SourcePriority.Count;
    }

    private static bool IsPreferred(string? status, SurvivorshipPolicy policy) =>
        status is not null && policy.PreferredStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);
}

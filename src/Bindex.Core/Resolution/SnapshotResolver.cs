using Bindex.Core.Mapping;

namespace Bindex.Core.Resolution;

/// <summary>A resolved snapshot of every source at one moment: the input to a sync.</summary>
public sealed record ResolvedSnapshot(IdentityResolution Identities, LinkResolution Links, IReadOnlyList<MappingIssue> MappingIssues);

public static class SnapshotResolver
{
    /// <summary>Resolves the mapped output of every source together, so records from different sources can meet.</summary>
    public static ResolvedSnapshot Resolve(IReadOnlyCollection<MappingOutput> sources, SurvivorshipPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var identities = IdentityResolver.Resolve(sources.SelectMany(s => s.Entities), policy);
        var links = new LinkResolver(identities).Resolve(sources.SelectMany(s => s.Relationships), sources.SelectMany(s => s.Grants));
        return new ResolvedSnapshot(identities, links, [.. sources.SelectMany(s => s.Issues)]);
    }
}

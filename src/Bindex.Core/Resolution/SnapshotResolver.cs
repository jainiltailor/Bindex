using Bindex.Core.Mapping;

namespace Bindex.Core.Resolution;

/// <summary>A resolved snapshot of every source at one moment: the input to a sync.</summary>
public sealed record ResolvedSnapshot(
    IdentityResolution Identities,
    LinkResolution Links,
    IReadOnlyList<MappingIssue> MappingIssues,
    IReadOnlyList<ResolvedActivity>? Activities = null)
{
    public IReadOnlyList<ResolvedActivity> AllActivities => Activities ?? [];
}

public static class SnapshotResolver
{
    /// <summary>Resolves the mapped output of every source together, so records from different sources can meet.</summary>
    public static ResolvedSnapshot Resolve(IReadOnlyCollection<MappingOutput> sources, SurvivorshipPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var identities = IdentityResolver.Resolve(sources.SelectMany(s => s.Entities), policy);
        var resolver = new LinkResolver(identities);
        var links = resolver.Resolve(sources.SelectMany(s => s.Relationships), sources.SelectMany(s => s.Grants));
        var (activities, activityReview) = ActivityResolver.Resolve(resolver, sources.SelectMany(s => s.AllActivities));
        var mapped = links.Relationships.Select(r => (r.Type, r.From, r.To)).ToHashSet();
        var inferred = ActivityResolver.InferUses(activities).Where(r => !mapped.Contains((r.Type, r.From, r.To))).ToList();
        if (inferred.Count > 0 || activityReview.Count > 0)
        {
            links = links with { Relationships = [.. links.Relationships, .. inferred], Review = [.. links.Review, .. activityReview] };
        }

        return new ResolvedSnapshot(identities, links, [.. sources.SelectMany(s => s.Issues)], activities);
    }
}

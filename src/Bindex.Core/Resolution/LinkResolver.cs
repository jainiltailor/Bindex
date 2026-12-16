using Bindex.Core.Mapping;
using Bindex.Core.Model;

namespace Bindex.Core.Resolution;

/// <summary>A canonical reference to one resolved entity.</summary>
public sealed record EntityRef(EntityType Type, string Key)
{
    public override string ToString() => $"{Type}:{Key}";
}

public enum EndpointStatus
{
    Resolved,
    Unresolved,
    Ambiguous,
}

/// <summary>The outcome of looking up one endpoint.</summary>
public sealed record EndpointResolution(EndpointStatus Status, EntityRef? Entity, IReadOnlyList<string> Candidates);

/// <summary>A relationship between two resolved entities, with how it was found and the rows behind it.</summary>
public sealed record ResolvedRelationship(
    string Type,
    EntityRef From,
    EntityRef To,
    LinkDerivation Derivation,
    Confidence Confidence,
    IReadOnlyDictionary<string, string?> Properties,
    IReadOnlyList<SourceRowRef> Evidence);

/// <summary>A permission between resolved entities, with the rows behind it.</summary>
public sealed record ResolvedGrant(
    EntityRef Principal,
    string Privilege,
    EntityRef Resource,
    string? Scope,
    LinkDerivation Derivation,
    Confidence Confidence,
    IReadOnlyList<SourceRowRef> Evidence);

/// <summary>Something a person should look at: an endpoint that matched several entities, or none.</summary>
public sealed record ReviewItem(string Kind, string Description, SourceRowRef Origin);

public sealed record LinkResolution(
    IReadOnlyList<ResolvedRelationship> Relationships,
    IReadOnlyList<ResolvedGrant> Grants,
    IReadOnlyList<ReviewItem> Review);

/// <summary>
/// Turns mapped relationships and grants into links between resolved entities. An endpoint given by
/// canonical key must name an entity that exists; one given by a match key must match exactly one
/// entity. Anything else goes to review rather than being guessed.
/// </summary>
public sealed class LinkResolver
{
    /// <summary>Confidence when an endpoint was found through a match key rather than the canonical key.</summary>
    public static readonly Confidence ViaMatchKey = new(0.95);

    private readonly HashSet<EntityRef> _known;
    private readonly Dictionary<(EntityType, string, string), List<string>> _byMatch;

    public LinkResolver(IdentityResolution identities)
    {
        ArgumentNullException.ThrowIfNull(identities);
        _known = identities.Entities.Select(e => new EntityRef(e.Type, e.Key)).ToHashSet();
        _byMatch = [];
        foreach (var entity in identities.Entities)
        {
            foreach (var (name, values) in entity.MatchKeys)
            {
                foreach (var value in values)
                {
                    var index = (entity.Type, name, value);
                    if (!_byMatch.TryGetValue(index, out var keys))
                    {
                        _byMatch[index] = keys = [];
                    }

                    keys.Add(entity.Key);
                }
            }
        }
    }

    public EndpointResolution ResolveEndpoint(EndpointValue endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (endpoint.MatchName is null)
        {
            var reference = new EntityRef(endpoint.Type, endpoint.Value);
            return _known.Contains(reference)
                ? new EndpointResolution(EndpointStatus.Resolved, reference, [endpoint.Value])
                : new EndpointResolution(EndpointStatus.Unresolved, null, []);
        }

        if (!_byMatch.TryGetValue((endpoint.Type, endpoint.MatchName, endpoint.Value), out var keys) || keys.Count == 0)
        {
            return new EndpointResolution(EndpointStatus.Unresolved, null, []);
        }

        var distinct = keys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return distinct.Count == 1
            ? new EndpointResolution(EndpointStatus.Resolved, new EntityRef(endpoint.Type, distinct[0]), distinct)
            : new EndpointResolution(EndpointStatus.Ambiguous, null, distinct);
    }

    public LinkResolution Resolve(IEnumerable<MappedRelationship> relationships, IEnumerable<MappedGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(relationships);
        ArgumentNullException.ThrowIfNull(grants);

        var review = new List<ReviewItem>();
        var links = new Dictionary<(string, EntityRef, EntityRef), (MappedRelationship First, Confidence Confidence, List<SourceRowRef> Evidence)>();
        foreach (var r in relationships)
        {
            if (Both(r.From, r.To, r.Origin, $"{r.Type} link", review) is not { } ends)
            {
                continue;
            }

            var (from, to, confidence) = ends;

            var id = (r.Type, from, to);
            if (links.TryGetValue(id, out var existing))
            {
                existing.Evidence.Add(r.Origin);
                links[id] = (existing.First, Max(existing.Confidence, confidence), existing.Evidence);
            }
            else
            {
                links[id] = (r, confidence, [r.Origin]);
            }
        }

        var permissions = new Dictionary<(EntityRef, string, EntityRef), (MappedGrant First, Confidence Confidence, List<SourceRowRef> Evidence)>();
        foreach (var g in grants)
        {
            if (Both(g.Principal, g.Resource, g.Origin, $"'{g.Privilege}' grant", review) is not { } ends)
            {
                continue;
            }

            var (principal, resource, confidence) = ends;

            var id = (principal, g.Privilege, resource);
            if (permissions.TryGetValue(id, out var existing))
            {
                existing.Evidence.Add(g.Origin);
                permissions[id] = (existing.First, Max(existing.Confidence, confidence), existing.Evidence);
            }
            else
            {
                permissions[id] = (g, confidence, [g.Origin]);
            }
        }

        return new LinkResolution(
            [.. links.Select(kv => new ResolvedRelationship(
                kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, LinkDerivation.Implied, kv.Value.Confidence,
                kv.Value.First.Properties, kv.Value.Evidence))],
            [.. permissions.Select(kv => new ResolvedGrant(
                kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, kv.Value.First.Scope, LinkDerivation.Explicit, kv.Value.Confidence,
                kv.Value.Evidence))],
            review);
    }

    private (EntityRef, EntityRef, Confidence)? Both(EndpointValue a, EndpointValue b, SourceRowRef origin, string what, List<ReviewItem> review)
    {
        var first = ResolveEndpoint(a);
        var second = ResolveEndpoint(b);
        foreach (var (endpoint, result) in new[] { (a, first), (b, second) })
        {
            switch (result.Status)
            {
                case EndpointStatus.Ambiguous:
                    review.Add(new ReviewItem("ambiguous-endpoint",
                        $"{what}: {endpoint} matches {result.Candidates.Count} entities ({string.Join(", ", result.Candidates)})", origin));
                    break;
                case EndpointStatus.Unresolved:
                    review.Add(new ReviewItem("unresolved-endpoint", $"{what}: no entity for {endpoint}", origin));
                    break;
                default:
                    break;
            }
        }

        if (first.Entity is null || second.Entity is null)
        {
            return null;
        }

        var confidence = a.MatchName is null && b.MatchName is null ? Confidence.Certain : ViaMatchKey;
        return (first.Entity, second.Entity, confidence);
    }

    private static Confidence Max(Confidence a, Confidence b) => a >= b ? a : b;
}

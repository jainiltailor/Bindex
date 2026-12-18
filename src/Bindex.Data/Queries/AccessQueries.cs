using System.Linq.Expressions;
using Bindex.Core.Model;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Queries;

/// <summary>
/// A grant that applies to a principal, either directly or through the groups it belongs to.
/// <see cref="Via"/> lists the groups from the principal to the grant's holder, nearest first; it is empty for a direct grant.
/// <see cref="Wildcard"/> is true when the grant is on a "covers everything" resource such as <c>site:*</c>.
/// </summary>
public sealed record EffectiveGrant(GrantSnapshot Grant, IReadOnlyList<Guid> Via, bool Wildcard);

/// <summary>Everything one principal can reach, and every group it belongs to (directly or through nesting).</summary>
public sealed record EffectiveAccess(
    Guid PrincipalId,
    IReadOnlyList<Guid> Groups,
    IReadOnlyList<EffectiveGrant> Grants,
    bool Truncated);

/// <summary>
/// One entity that can reach a resource through one grant. <see cref="Via"/> lists the groups from the entity to the grant's
/// holder, nearest first; it is empty when the entity holds the grant itself.
/// </summary>
public sealed record AccessHolder(Guid EntityId, GrantSnapshot Grant, IReadOnlyList<Guid> Via, bool Wildcard);

/// <summary>
/// Answers "what can this principal reach" and "who can reach this resource" by following membership edges, including
/// groups nested in groups. Nesting is followed up to <see cref="MaxNestingDepth"/> levels; cycles are harmless.
/// </summary>
/// <remarks>
/// A Resource whose canonical key ends in <c>:*</c> (for example <c>site:*</c>) covers every Resource whose key has the same
/// prefix. A grant on it is reported for each of those resources.
/// </remarks>
public sealed class AccessQueries(BindexDbContext db)
{
    public const string MembershipEdgeType = "MEMBER_OF";
    public const int MaxNestingDepth = 16;

    public async Task<EffectiveAccess> GetEffectiveAccessAsync(Guid principalId, DateTimeOffset? asOf = null, CancellationToken ct = default)
    {
        var (cameFrom, truncated) = await WalkAsync(principalId, upwards: true, asOf, ct);
        var holders = cameFrom.Keys.ToArray();

        var grants = await db.Grants.AsNoTracking()
            .Where(GrantValidAt(asOf))
            .Where(g => holders.Contains(g.PrincipalId))
            .Select(g => new GrantSnapshot(
                g.Id, g.PrincipalId, g.Privilege, g.ResourceId, g.ViaEntityId, g.Derivation, g.Confidence, g.ValidFrom, g.ValidTo))
            .ToListAsync(ct);

        var wildcards = await WildcardResourcesAsync([.. grants.Select(g => g.ResourceId).Distinct()], ct);

        var effective = grants
            .Select(g => new EffectiveGrant(g, PathTo(g.PrincipalId, principalId, cameFrom), wildcards.Contains(g.ResourceId)))
            .OrderBy(e => e.Via.Count)
            .ThenBy(e => e.Grant.Privilege, StringComparer.Ordinal)
            .ThenBy(e => e.Grant.Id)
            .ToList();

        return new EffectiveAccess(principalId, [.. cameFrom.Keys.Where(k => k != principalId)], effective, truncated);
    }

    /// <summary>Every entity that can reach the resource, through each grant that gives it access.</summary>
    public async Task<IReadOnlyList<AccessHolder>> GetHoldersAsync(Guid resourceId, DateTimeOffset? asOf = null, CancellationToken ct = default)
    {
        var resourceIds = new List<Guid> { resourceId };
        var wildcardId = await CoveringWildcardAsync(resourceId, ct);
        if (wildcardId is { } w)
        {
            resourceIds.Add(w);
        }

        var grants = await db.Grants.AsNoTracking()
            .Where(GrantValidAt(asOf))
            .Where(g => resourceIds.Contains(g.ResourceId))
            .Select(g => new GrantSnapshot(
                g.Id, g.PrincipalId, g.Privilege, g.ResourceId, g.ViaEntityId, g.Derivation, g.Confidence, g.ValidFrom, g.ValidTo))
            .ToListAsync(ct);

        var holders = new List<AccessHolder>();
        foreach (var byPrincipal in grants.GroupBy(g => g.PrincipalId))
        {
            var (cameFrom, _) = await WalkAsync(byPrincipal.Key, upwards: false, asOf, ct);
            foreach (var grant in byPrincipal)
            {
                holders.AddRange(cameFrom.Keys.Select(entity => new AccessHolder(
                    entity, grant, PathTo(entity, byPrincipal.Key, cameFrom, reverse: true), grant.ResourceId == wildcardId)));
            }
        }

        return [.. holders.OrderBy(h => h.Via.Count).ThenBy(h => h.EntityId).ThenBy(h => h.Grant.Id)];
    }

    /// <summary>
    /// Breadth-first walk over membership edges from <paramref name="start"/>: up to the groups it belongs to, or down to the
    /// members of a group. Returns, for every entity reached, the entity it was reached from (the start maps to itself).
    /// </summary>
    private async Task<(Dictionary<Guid, Guid> CameFrom, bool Truncated)> WalkAsync(
        Guid start, bool upwards, DateTimeOffset? asOf, CancellationToken ct)
    {
        var cameFrom = new Dictionary<Guid, Guid> { [start] = start };
        var frontier = new List<Guid> { start };

        for (var level = 0; level < MaxNestingDepth && frontier.Count > 0; level++)
        {
            var ids = frontier.ToArray();
            var memberships = db.Edges.AsNoTracking().Where(EdgeValidAt(asOf)).Where(e => e.Type == MembershipEdgeType);
            var pairs = upwards
                ? await memberships.Where(e => ids.Contains(e.FromEntityId)).Select(e => new { Near = e.FromEntityId, Far = e.ToEntityId }).ToListAsync(ct)
                : await memberships.Where(e => ids.Contains(e.ToEntityId)).Select(e => new { Near = e.ToEntityId, Far = e.FromEntityId }).ToListAsync(ct);

            frontier = [];
            foreach (var pair in pairs.OrderBy(p => p.Near).ThenBy(p => p.Far))
            {
                if (cameFrom.TryAdd(pair.Far, pair.Near))
                {
                    frontier.Add(pair.Far);
                }
            }
        }

        return (cameFrom, frontier.Count > 0);
    }

    /// <summary>
    /// The groups between <paramref name="origin"/> and <paramref name="target"/>, nearest to <paramref name="origin"/> first.
    /// For an upward walk the origin is the principal and the target the grant holder; for a downward walk the roles swap.
    /// </summary>
    private static List<Guid> PathTo(Guid target, Guid origin, Dictionary<Guid, Guid> cameFrom, bool reverse = false)
    {
        var path = new List<Guid>();
        if (target == origin)
        {
            return path;
        }

        for (var node = target; node != origin; node = cameFrom[node])
        {
            path.Add(node);
        }

        if (reverse)
        {
            // Downward walk: path runs member -> ... -> holder's child; add the holder and drop the member itself.
            path.RemoveAt(0);
            path.Add(origin);
            return path;
        }

        path.Reverse();
        return path;
    }

    private async Task<HashSet<Guid>> WildcardResourcesAsync(Guid[] resourceIds, CancellationToken ct) =>
        [.. await db.Entities.AsNoTracking()
            .Where(e => resourceIds.Contains(e.Id) && e.Type == EntityType.Resource && e.CanonicalKey.EndsWith(":*"))
            .Select(e => e.Id)
            .ToListAsync(ct)];

    private async Task<Guid?> CoveringWildcardAsync(Guid resourceId, CancellationToken ct)
    {
        var resource = await db.Entities.AsNoTracking()
            .Where(e => e.Id == resourceId)
            .Select(e => new { e.Type, e.CanonicalKey })
            .SingleOrDefaultAsync(ct);

        if (resource is null || resource.Type != EntityType.Resource || resource.CanonicalKey.EndsWith(":*", StringComparison.Ordinal))
        {
            return null;
        }

        var colon = resource.CanonicalKey.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return null;
        }

        var wildcardKey = string.Concat(resource.CanonicalKey.AsSpan(0, colon), ":*");
        return await db.Entities.AsNoTracking()
            .Where(e => e.Type == EntityType.Resource && e.CanonicalKey == wildcardKey && e.RemovedAt == null)
            .Select(e => (Guid?)e.Id)
            .SingleOrDefaultAsync(ct);
    }

    private static Expression<Func<Edge, bool>> EdgeValidAt(DateTimeOffset? asOf) =>
        asOf is null
            ? e => e.ValidTo == null
            : e => e.ValidFrom <= asOf.Value && (e.ValidTo == null || e.ValidTo > asOf.Value);

    private static Expression<Func<AccessGrant, bool>> GrantValidAt(DateTimeOffset? asOf) =>
        asOf is null
            ? g => g.ValidTo == null
            : g => g.ValidFrom <= asOf.Value && (g.ValidTo == null || g.ValidTo > asOf.Value);
}

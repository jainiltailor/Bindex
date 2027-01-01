using System.Linq.Expressions;
using Bindex.Core.Model;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Queries;

/// <summary>An entity as it stood at one moment.</summary>
public sealed record EntitySnapshot(
    Guid Id,
    EntityType Type,
    string CanonicalKey,
    string DisplayName,
    string? Status,
    string Attributes,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidTo);

/// <summary>An edge as it stood at one moment.</summary>
public sealed record EdgeSnapshot(
    Guid Id,
    string Type,
    Guid FromEntityId,
    Guid ToEntityId,
    LinkDerivation Derivation,
    double Confidence,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidTo);

/// <summary>A grant as it stood at one moment.</summary>
public sealed record GrantSnapshot(
    Guid Id,
    Guid PrincipalId,
    string Privilege,
    Guid ResourceId,
    Guid? ViaEntityId,
    LinkDerivation Derivation,
    double Confidence,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidTo);

/// <summary>The entities and edges around one focal entity.</summary>
public sealed record Neighbourhood(
    Guid FocalEntityId,
    IReadOnlyList<EntitySnapshot> Nodes,
    IReadOnlyList<EdgeSnapshot> Edges,
    bool Truncated);

/// <summary>
/// Reads the canonical graph, either as it is now (<c>asOf</c> = null) or as it stood at a past moment.
/// </summary>
public sealed class GraphQueries(BindexDbContext db)
{
    private const int EdgesPerSlot = 4;
    private const int EdgeMargin = 50;

    public const int MaxDepth = 3;

    public Task<Guid?> FindEntityIdAsync(EntityType type, string canonicalKey, CancellationToken ct = default) =>
        db.Entities.AsNoTracking()
            .Where(e => e.Type == type && e.CanonicalKey == canonicalKey)
            .Select(e => (Guid?)e.Id)
            .SingleOrDefaultAsync(ct);

    /// <summary>Finds current entities whose name or key contains the text (case-insensitive), optionally of one type.</summary>
    public async Task<IReadOnlyList<EntitySnapshot>> SearchAsync(
        string? text, EntityType? type = null, int limit = 50, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var pattern = $"%{EscapeLike(text?.Trim() ?? string.Empty)}%";

        // Two narrow look-ups that each use a trigram index, combined, rather than one OR across a join
        // (which PostgreSQL can only answer by reading every current entity).
        var byName = db.EntityVersions.AsNoTracking()
            .Where(v => v.ValidTo == null && EF.Functions.ILike(v.DisplayName, pattern, "\\"))
            .Select(v => v.EntityId);
        var byKey = db.Entities.AsNoTracking()
            .Where(e => EF.Functions.ILike(e.CanonicalKey, pattern, "\\"))
            .Select(e => e.Id);
        var matches = byName.Union(byKey);

        return await db.EntityVersions.AsNoTracking()
            .Where(v => v.ValidTo == null && matches.Contains(v.EntityId))
            .Join(db.Entities, v => v.EntityId, e => e.Id, (v, e) => new { v, e })
            .Where(x => type == null || x.e.Type == type)
            .OrderBy(x => x.v.DisplayName)
            .ThenBy(x => x.e.Id)
            .Take(limit)
            .Select(x => new EntitySnapshot(x.e.Id, x.e.Type, x.e.CanonicalKey, x.v.DisplayName, x.v.Status, x.v.Attributes, x.v.ValidFrom, x.v.ValidTo))
            .ToListAsync(ct);
    }

    public async Task<EntitySnapshot?> GetEntityAsync(Guid entityId, DateTimeOffset? asOf = null, CancellationToken ct = default)
    {
        var list = await GetEntitiesAsync([entityId], asOf, ct);
        return list.Count == 0 ? null : list[0];
    }

    public async Task<IReadOnlyList<EntitySnapshot>> GetEntitiesAsync(
        IReadOnlyCollection<Guid> entityIds, DateTimeOffset? asOf = null, CancellationToken ct = default)
    {
        var ids = entityIds.ToArray();
        return await db.EntityVersions.AsNoTracking()
            .Where(VersionValidAt(asOf))
            .Where(v => ids.Contains(v.EntityId))
            .Join(db.Entities, v => v.EntityId, e => e.Id, (v, e) => new EntitySnapshot(
                e.Id, e.Type, e.CanonicalKey, v.DisplayName, v.Status, v.Attributes, v.ValidFrom, v.ValidTo))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<EdgeSnapshot>> GetEdgesAsync(Guid entityId, DateTimeOffset? asOf = null, CancellationToken ct = default) =>
        await db.Edges.AsNoTracking()
            .Where(EdgeValidAt(asOf))
            .Where(e => e.FromEntityId == entityId || e.ToEntityId == entityId)
            .Select(e => new EdgeSnapshot(e.Id, e.Type, e.FromEntityId, e.ToEntityId, e.Derivation, e.Confidence, e.ValidFrom, e.ValidTo))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<GrantSnapshot>> GetGrantsAsync(Guid entityId, DateTimeOffset? asOf = null, CancellationToken ct = default) =>
        await db.Grants.AsNoTracking()
            .Where(GrantValidAt(asOf))
            .Where(g => g.PrincipalId == entityId || g.ResourceId == entityId)
            .Select(g => new GrantSnapshot(
                g.Id, g.PrincipalId, g.Privilege, g.ResourceId, g.ViaEntityId, g.Derivation, g.Confidence, g.ValidFrom, g.ValidTo))
            .ToListAsync(ct);

    /// <summary>
    /// Walks edges outward from a focal entity, breadth first, up to <paramref name="depth"/> hops and
    /// <paramref name="maxNodes"/> nodes. <see cref="Neighbourhood.Truncated"/> is true when the cap was hit.
    /// </summary>
    public async Task<Neighbourhood> GetNeighbourhoodAsync(
        Guid focalEntityId, int depth = 1, int maxNodes = 200, DateTimeOffset? asOf = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(depth, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(depth, MaxDepth);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxNodes, 1);

        var visited = new HashSet<Guid> { focalEntityId };
        var edges = new Dictionary<Guid, EdgeSnapshot>();
        var frontier = new List<Guid> { focalEntityId };
        var truncated = false;

        for (var hop = 0; hop < depth && frontier.Count > 0 && !truncated; hop++)
        {
            var ids = frontier.ToArray();

            // A hub (a site with 300,000 devices) must not read every edge to show 200 nodes: read enough
            // edges to fill the remaining slots with a margin for edges between nodes already shown.
            var limit = ((maxNodes - visited.Count) * EdgesPerSlot) + EdgeMargin;
            var hopEdges = await db.Edges.AsNoTracking()
                .Where(EdgeValidAt(asOf))
                .Where(e => ids.Contains(e.FromEntityId) || ids.Contains(e.ToEntityId))
                .Take(limit)
                .Select(e => new EdgeSnapshot(e.Id, e.Type, e.FromEntityId, e.ToEntityId, e.Derivation, e.Confidence, e.ValidFrom, e.ValidTo))
                .ToListAsync(ct);
            if (hopEdges.Count >= limit)
            {
                truncated = true;
            }

            hopEdges.Sort((a, b) => a.Id.CompareTo(b.Id));

            var next = new List<Guid>();
            foreach (var edge in hopEdges)
            {
                foreach (var other in new[] { edge.FromEntityId, edge.ToEntityId })
                {
                    if (visited.Contains(other))
                    {
                        continue;
                    }

                    if (visited.Count >= maxNodes)
                    {
                        truncated = true;
                        continue;
                    }

                    visited.Add(other);
                    next.Add(other);
                }

                if (visited.Contains(edge.FromEntityId) && visited.Contains(edge.ToEntityId))
                {
                    edges.TryAdd(edge.Id, edge);
                }
            }

            frontier = next;
        }

        var nodes = await GetEntitiesAsync(visited, asOf, ct);
        return new Neighbourhood(focalEntityId, nodes, [.. edges.Values], truncated);
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static Expression<Func<EntityVersion, bool>> VersionValidAt(DateTimeOffset? asOf) =>
        asOf is null
            ? v => v.ValidTo == null
            : v => v.ValidFrom <= asOf.Value && (v.ValidTo == null || v.ValidTo > asOf.Value);

    private static Expression<Func<Edge, bool>> EdgeValidAt(DateTimeOffset? asOf) =>
        asOf is null
            ? e => e.ValidTo == null
            : e => e.ValidFrom <= asOf.Value && (e.ValidTo == null || e.ValidTo > asOf.Value);

    private static Expression<Func<AccessGrant, bool>> GrantValidAt(DateTimeOffset? asOf) =>
        asOf is null
            ? g => g.ValidTo == null
            : g => g.ValidFrom <= asOf.Value && (g.ValidTo == null || g.ValidTo > asOf.Value);
}

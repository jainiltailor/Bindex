using Bindex.Core.Model;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Store;

/// <summary>
/// Writes to the canonical graph. Nothing is ever updated in place: a change closes the current
/// version (sets ValidTo) and opens a new one, so the graph can be read as it stood at any moment.
/// All times must be UTC.
/// </summary>
public sealed class GraphStore(BindexDbContext db)
{
    public async Task<SourceSystem> EnsureSourceAsync(string name, string kind, DateTimeOffset at, CancellationToken ct = default)
    {
        var source = await db.Sources.SingleOrDefaultAsync(s => s.Name == name, ct);
        if (source is not null)
        {
            return source;
        }

        source = new SourceSystem { Id = Guid.CreateVersion7(at), Name = name, Kind = kind, CreatedAt = at };
        db.Sources.Add(source);
        await db.SaveChangesAsync(ct);
        return source;
    }

    public async Task<CanonicalEntity> AddEntityAsync(
        EntityType type,
        string canonicalKey,
        string displayName,
        DateTimeOffset at,
        string? status = null,
        string attributes = "{}",
        CancellationToken ct = default)
    {
        var entity = new CanonicalEntity
        {
            Id = Guid.CreateVersion7(at),
            Type = type,
            CanonicalKey = canonicalKey,
            FirstSeen = at,
            LastSeen = at,
        };
        entity.Versions.Add(new EntityVersion
        {
            EntityId = entity.Id,
            DisplayName = displayName,
            Status = status,
            Attributes = attributes,
            ValidFrom = at,
        });

        db.Entities.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity;
    }

    /// <summary>Opens a new version when any attribute differs. Returns false when nothing changed.</summary>
    public async Task<bool> ReviseEntityAsync(
        Guid entityId,
        string displayName,
        string? status,
        string attributes,
        DateTimeOffset at,
        CancellationToken ct = default)
    {
        var entity = await db.Entities.SingleAsync(e => e.Id == entityId, ct);
        entity.LastSeen = at;

        var current = await db.EntityVersions.SingleAsync(v => v.EntityId == entityId && v.ValidTo == null, ct);
        var unchanged = current.DisplayName == displayName
            && current.Status == status
            && JsonText.SemanticallyEqual(current.Attributes, attributes);

        if (unchanged)
        {
            await db.SaveChangesAsync(ct);
            return false;
        }

        current.ValidTo = at;
        db.EntityVersions.Add(new EntityVersion
        {
            EntityId = entityId,
            DisplayName = displayName,
            Status = status,
            Attributes = attributes,
            ValidFrom = at,
        });

        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Marks an entity as gone and closes its current version, edges and grants.</summary>
    public async Task MarkRemovedAsync(Guid entityId, DateTimeOffset at, CancellationToken ct = default)
    {
        var entity = await db.Entities.SingleAsync(e => e.Id == entityId, ct);
        entity.RemovedAt = at;

        await db.EntityVersions.Where(v => v.EntityId == entityId && v.ValidTo == null)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.ValidTo, at), ct);
        await db.Edges.Where(e => (e.FromEntityId == entityId || e.ToEntityId == entityId) && e.ValidTo == null)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ValidTo, at), ct);
        await db.Grants.Where(g => (g.PrincipalId == entityId || g.ResourceId == entityId) && g.ValidTo == null)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.ValidTo, at), ct);

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Opens an edge, or returns the current one when the same edge is already open.</summary>
    public async Task<Edge> OpenEdgeAsync(
        string type,
        Guid fromEntityId,
        Guid toEntityId,
        LinkDerivation derivation,
        Confidence confidence,
        DateTimeOffset at,
        string properties = "{}",
        string? ruleId = null,
        CancellationToken ct = default)
    {
        var existing = await db.Edges.SingleOrDefaultAsync(
            e => e.Type == type && e.FromEntityId == fromEntityId && e.ToEntityId == toEntityId && e.ValidTo == null, ct);
        if (existing is not null)
        {
            return existing;
        }

        var edge = new Edge
        {
            Id = Guid.CreateVersion7(at),
            Type = type,
            FromEntityId = fromEntityId,
            ToEntityId = toEntityId,
            Derivation = derivation,
            Confidence = confidence.Value,
            Properties = properties,
            RuleId = ruleId,
            ValidFrom = at,
        };
        db.Edges.Add(edge);
        await db.SaveChangesAsync(ct);
        return edge;
    }

    /// <summary>Closes the current edge. Returns false when no such edge is open.</summary>
    public async Task<bool> CloseEdgeAsync(string type, Guid fromEntityId, Guid toEntityId, DateTimeOffset at, CancellationToken ct = default)
    {
        var closed = await db.Edges
            .Where(e => e.Type == type && e.FromEntityId == fromEntityId && e.ToEntityId == toEntityId && e.ValidTo == null)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ValidTo, at), ct);
        return closed > 0;
    }

    /// <summary>Opens a grant, or returns the current one when the same grant is already open.</summary>
    public async Task<AccessGrant> OpenGrantAsync(
        Guid principalId,
        string privilege,
        Guid resourceId,
        LinkDerivation derivation,
        Confidence confidence,
        DateTimeOffset at,
        Guid? viaEntityId = null,
        string? scope = null,
        CancellationToken ct = default)
    {
        var existing = await db.Grants.SingleOrDefaultAsync(
            g => g.PrincipalId == principalId && g.Privilege == privilege && g.ResourceId == resourceId
                && g.ViaEntityId == viaEntityId && g.ValidTo == null, ct);
        if (existing is not null)
        {
            return existing;
        }

        var grant = new AccessGrant
        {
            Id = Guid.CreateVersion7(at),
            PrincipalId = principalId,
            Privilege = privilege,
            ResourceId = resourceId,
            ViaEntityId = viaEntityId,
            Scope = scope,
            Derivation = derivation,
            Confidence = confidence.Value,
            ValidFrom = at,
        };
        db.Grants.Add(grant);
        await db.SaveChangesAsync(ct);
        return grant;
    }

    /// <summary>Closes the current grant. Returns false when no such grant is open.</summary>
    public async Task<bool> CloseGrantAsync(
        Guid principalId, string privilege, Guid resourceId, Guid? viaEntityId, DateTimeOffset at, CancellationToken ct = default)
    {
        var closed = await db.Grants
            .Where(g => g.PrincipalId == principalId && g.Privilege == privilege && g.ResourceId == resourceId
                && g.ViaEntityId == viaEntityId && g.ValidTo == null)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.ValidTo, at), ct);
        return closed > 0;
    }
}

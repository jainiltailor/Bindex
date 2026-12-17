using Bindex.Core.Model;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Queries;

/// <summary>An audit event as shown to people: the subject is described, not just referenced by id.</summary>
public sealed record AuditEntry(
    long Id,
    DateTimeOffset OccurredAt,
    DateTimeOffset ObservedAt,
    AuditChannel Channel,
    string EventType,
    SubjectKind SubjectKind,
    Guid SubjectId,
    string? Before,
    string? After,
    string? Actor);

/// <summary>Reads the audit log: recent events, or the timeline of one entity.</summary>
public sealed class AuditQueries(BindexDbContext db)
{
    public const int MaxPageSize = 500;

    /// <summary>Newest first. Pass the last id you saw as <paramref name="beforeId"/> for the next page.</summary>
    public async Task<IReadOnlyList<AuditEntry>> RecentAsync(
        int limit = 100, long? beforeId = null, string? eventType = null, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, MaxPageSize);
        return await db.AuditEvents.AsNoTracking()
            .Where(e => beforeId == null || e.Id < beforeId)
            .Where(e => eventType == null || e.EventType == eventType)
            .OrderByDescending(e => e.Id)
            .Take(limit)
            .Select(e => new AuditEntry(e.Id, e.OccurredAt, e.ObservedAt, e.Channel, e.EventType, e.SubjectKind, e.SubjectId, e.Before, e.After, e.Actor))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Everything that happened to one entity, newest first: changes to the entity itself and to every
    /// edge or grant that touches it, current or closed.
    /// </summary>
    public async Task<IReadOnlyList<AuditEntry>> TimelineAsync(Guid entityId, int limit = 200, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, MaxPageSize);
        var edgeIds = db.Edges.Where(e => e.FromEntityId == entityId || e.ToEntityId == entityId).Select(e => e.Id);
        var grantIds = db.Grants.Where(g => g.PrincipalId == entityId || g.ResourceId == entityId).Select(g => g.Id);

        return await db.AuditEvents.AsNoTracking()
            .Where(e => (e.SubjectKind == SubjectKind.Entity && e.SubjectId == entityId)
                || (e.SubjectKind == SubjectKind.Edge && edgeIds.Contains(e.SubjectId))
                || (e.SubjectKind == SubjectKind.Grant && grantIds.Contains(e.SubjectId)))
            .OrderByDescending(e => e.Id)
            .Take(limit)
            .Select(e => new AuditEntry(e.Id, e.OccurredAt, e.ObservedAt, e.Channel, e.EventType, e.SubjectKind, e.SubjectId, e.Before, e.After, e.Actor))
            .ToListAsync(ct);
    }
}

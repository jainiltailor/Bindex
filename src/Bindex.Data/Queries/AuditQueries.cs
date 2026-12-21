using Bindex.Core.Model;
using System.Text.Json;
using Bindex.Data.Sync;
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

/// <summary>One native activity event (a sign-in, a check-out) involving an entity, as actor or target.</summary>
public sealed record ActivityEntry(
    long Id,
    DateTimeOffset OccurredAt,
    string EventType,
    string? Source,
    Guid ActorId,
    string? ActorName,
    Guid? TargetId,
    string? TargetName,
    string Role,
    JsonElement? Details);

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
            .Where(e => !(e.Channel == AuditChannel.Native && e.EventType.StartsWith(SnapshotApplier.EventTypes.ActivityPrefix)))
            .Where(e => (e.SubjectKind == SubjectKind.Entity && e.SubjectId == entityId)
                || (e.SubjectKind == SubjectKind.Edge && edgeIds.Contains(e.SubjectId))
                || (e.SubjectKind == SubjectKind.Grant && grantIds.Contains(e.SubjectId)))
            .OrderByDescending(e => e.Id)
            .Take(limit)
            .Select(e => new AuditEntry(e.Id, e.OccurredAt, e.ObservedAt, e.Channel, e.EventType, e.SubjectKind, e.SubjectId, e.Before, e.After, e.Actor))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Native activity involving one entity, newest first by when it happened: events where it was the
    /// actor (the event's subject) or the target. Names are the entities' current display names.
    /// </summary>
    public async Task<IReadOnlyList<ActivityEntry>> ActivityAsync(Guid entityId, int limit = 100, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, MaxPageSize);
        var asTarget = JsonSerializer.Serialize(new Dictionary<string, Guid> { ["target_id"] = entityId });
        var rows = await db.AuditEvents.AsNoTracking()
            .Where(e => e.Channel == AuditChannel.Native && e.EventType.StartsWith(SnapshotApplier.EventTypes.ActivityPrefix))
            .Where(e => (e.SubjectKind == SubjectKind.Entity && e.SubjectId == entityId)
                || EF.Functions.JsonContains(e.After!, asTarget))
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
            .Take(limit)
            .Select(e => new { e.Id, e.OccurredAt, e.EventType, e.SubjectId, e.After })
            .ToListAsync(ct);

        var parsed = rows.Select(r => (Row: r, Body: Parse(r.After))).ToList();
        var ids = parsed.SelectMany(p => new[] { p.Row.SubjectId, p.Body.TargetId ?? Guid.Empty })
            .Where(id => id != Guid.Empty).Distinct().ToList();
        var names = await db.EntityVersions.AsNoTracking()
            .Where(v => ids.Contains(v.EntityId) && v.ValidTo == null)
            .Select(v => new { v.EntityId, v.DisplayName })
            .ToDictionaryAsync(v => v.EntityId, v => v.DisplayName, ct);

        return parsed.Select(p => new ActivityEntry(
                p.Row.Id,
                p.Row.OccurredAt,
                p.Row.EventType[SnapshotApplier.EventTypes.ActivityPrefix.Length..],
                p.Body.Source,
                p.Row.SubjectId,
                names.GetValueOrDefault(p.Row.SubjectId),
                p.Body.TargetId,
                p.Body.TargetId is { } t ? names.GetValueOrDefault(t) : null,
                p.Row.SubjectId == entityId ? "actor" : "target",
                p.Body.Details))
            .ToList();
    }

    private static (string? Source, Guid? TargetId, JsonElement? Details) Parse(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return (null, null, null);
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string? source = root.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        Guid? target = root.TryGetProperty("target_id", out var t) && t.ValueKind == JsonValueKind.String && t.TryGetGuid(out var g) ? g : null;
        JsonElement? details = root.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Object ? d.Clone() : null;
        return (source, target, details);
    }
}

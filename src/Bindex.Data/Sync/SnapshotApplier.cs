using System.Globalization;
using System.Text.Json;
using Bindex.Core.Mapping;
using Bindex.Core.Model;
using Bindex.Core.Resolution;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Sync;

/// <summary>Settings for applying one sync.</summary>
/// <param name="RemoveAfterMissedSyncs">How many consecutive syncs an entity may be missing before it counts as removed.</param>
/// <param name="Actor">Recorded on every audit event this sync writes.</param>
public sealed record SyncOptions(int RemoveAfterMissedSyncs = 1, string Actor = "sync");

/// <summary>What one sync changed.</summary>
public sealed record SyncReport(
    DateTimeOffset At,
    int EntitiesAdded,
    int EntitiesChanged,
    int EntitiesRemoved,
    int EdgesAdded,
    int EdgesRemoved,
    int GrantsAdded,
    int GrantsRemoved,
    int AuditEvents,
    int ActivityEvents = 0)
{
    public bool NothingChanged => AuditEvents == 0;
}

/// <summary>
/// Makes the canonical store match a resolved snapshot of every source, at one moment. Each difference
/// closes and opens versions (nothing is overwritten) and becomes an audit event, all in one transaction:
/// a sync is either recorded completely or not at all.
/// </summary>
public sealed class SnapshotApplier(BindexDbContext db, AuditLog audit)
{
    /// <summary>
    /// From this many new rows in one sync, they are written with PostgreSQL COPY instead of INSERT statements
    /// (a first load of a large estate). Smaller syncs use ordinary inserts.
    /// </summary>
    public int BulkInsertThreshold { get; set; } = 5_000;

    private const long ApplyLockId = 7_426_002;

    public static class EventTypes
    {
        public const string EntityAdded = "entity_added";
        public const string EntityRestored = "entity_restored";
        public const string EntityChanged = "entity_changed";
        public const string EntityRemoved = "entity_removed";
        public const string EdgeAdded = "edge_added";
        public const string EdgeRemoved = "edge_removed";
        public const string GrantAdded = "grant_added";
        public const string GrantRemoved = "grant_removed";

        /// <summary>Prefix of native events read from a source's activity log, such as "activity:sign_in".</summary>
        public const string ActivityPrefix = "activity:";
    }

    /// <summary>Applies a whole resolved snapshot, including any activity events it carries.</summary>
    public Task<SyncReport> ApplyAsync(ResolvedSnapshot snapshot, DateTimeOffset at, SyncOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return ApplyAsync(snapshot.Identities, snapshot.Links, snapshot.AllActivities, at, options, ct);
    }

    public Task<SyncReport> ApplyAsync(
        IdentityResolution identities,
        LinkResolution links,
        DateTimeOffset at,
        SyncOptions? options = null,
        CancellationToken ct = default) =>
        ApplyAsync(identities, links, [], at, options, ct);

    private async Task<SyncReport> ApplyAsync(
        IdentityResolution identities,
        LinkResolution links,
        IReadOnlyList<ResolvedActivity> activities,
        DateTimeOffset at,
        SyncOptions? options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(links);
        options ??= new SyncOptions();
        at = at.ToUniversalTime();

        audit.BulkInsertThreshold = BulkInsertThreshold;

        // Large snapshots add hundreds of thousands of rows: detect changes once before saving, not on every query.
        var autoDetect = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            return await ApplyCoreAsync(identities, links, activities, at, options, ct);
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }
    }

    private async Task<SyncReport> ApplyCoreAsync(
        IdentityResolution identities,
        LinkResolution links,
        IReadOnlyList<ResolvedActivity> activities,
        DateTimeOffset at,
        SyncOptions options,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // One sync at a time: a second caller (the worker and a "sync now" request) waits here, then
        // diffs against the state the first one committed.
        await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_xact_lock({ApplyLockId})", ct);
        var drafts = new List<AuditEventDraft>();
        int added = 0, changed = 0, removed = 0, edgesAdded = 0, edgesRemoved = 0, grantsAdded = 0, grantsRemoved = 0;

        // ---- Entities -------------------------------------------------------------------------
        var stored = await db.Entities.ToDictionaryAsync(e => (e.Type, e.CanonicalKey), ct);
        var currentVersions = await db.EntityVersions.Where(v => v.ValidTo == null).ToDictionaryAsync(v => v.EntityId, ct);
        var ids = new Dictionary<EntityRef, Guid>();
        var present = new HashSet<Guid>();
        var evidence = new Dictionary<(SubjectKind, Guid), IReadOnlyList<SourceRowRef>>();

        foreach (var entity in identities.Entities)
        {
            var attributes = AttributesJson(entity.Attributes);
            var state = StateJson(entity.DisplayName, entity.Status, attributes);

            if (!stored.TryGetValue((entity.Type, entity.Key), out var row))
            {
                row = new CanonicalEntity
                {
                    Id = Guid.CreateVersion7(at),
                    Type = entity.Type,
                    CanonicalKey = entity.Key,
                    FirstSeen = at,
                    LastSeen = at,
                };
                db.Entities.Add(row);
                db.EntityVersions.Add(NewVersion(row.Id, entity, attributes, at));
                stored[(entity.Type, entity.Key)] = row;
                drafts.Add(new AuditEventDraft(EventTypes.EntityAdded, SubjectKind.Entity, row.Id, null, state, at, Actor: options.Actor));
                added++;
            }
            else
            {
                row.LastSeen = at;
                row.MissedSyncs = 0;
                currentVersions.TryGetValue(row.Id, out var version);

                if (row.RemovedAt is not null || version is null)
                {
                    row.RemovedAt = null;
                    db.EntityVersions.Add(NewVersion(row.Id, entity, attributes, at));
                    drafts.Add(new AuditEventDraft(EventTypes.EntityRestored, SubjectKind.Entity, row.Id, null, state, at, Actor: options.Actor));
                    added++;
                }
                else if (version.DisplayName != entity.DisplayName || version.Status != entity.Status
                    || !JsonText.SemanticallyEqual(version.Attributes, attributes))
                {
                    var before = StateJson(version.DisplayName, version.Status, version.Attributes);
                    version.ValidTo = at;
                    db.EntityVersions.Add(NewVersion(row.Id, entity, attributes, at));
                    drafts.Add(new AuditEventDraft(EventTypes.EntityChanged, SubjectKind.Entity, row.Id, before, state, at, Actor: options.Actor));
                    changed++;
                }
            }

            ids[new EntityRef(entity.Type, entity.Key)] = row.Id;
            present.Add(row.Id);
            evidence[(SubjectKind.Entity, row.Id)] = entity.Origins;
        }

        // Entities missing from this snapshot: count the miss; remove once the limit is reached.
        var refById = stored.Values.ToDictionary(e => e.Id, e => new EntityRef(e.Type, e.CanonicalKey));
        var leaving = new List<CanonicalEntity>();
        var grace = new HashSet<Guid>();
        foreach (var row in stored.Values.Where(e => e.RemovedAt is null && !present.Contains(e.Id)))
        {
            row.MissedSyncs++;
            if (row.MissedSyncs >= options.RemoveAfterMissedSyncs)
            {
                leaving.Add(row);
            }
            else
            {
                grace.Add(row.Id); // keep it, and its links, for now
            }
        }

        // ---- Edges ----------------------------------------------------------------------------
        var openEdges = await db.Edges.Where(e => e.ValidTo == null).ToListAsync(ct);
        var wantedEdges = links.Relationships
            .Where(r => ids.ContainsKey(r.From) && ids.ContainsKey(r.To))
            .ToDictionary(r => (r.Type, ids[r.From], ids[r.To]));

        foreach (var edge in openEdges)
        {
            if (wantedEdges.Remove((edge.Type, edge.FromEntityId, edge.ToEntityId), out var kept))
            {
                evidence[(SubjectKind.Edge, edge.Id)] = kept.Evidence;
                continue;
            }

            if (grace.Contains(edge.FromEntityId) || grace.Contains(edge.ToEntityId))
            {
                continue;
            }

            edge.ValidTo = at;
            drafts.Add(new AuditEventDraft(EventTypes.EdgeRemoved, SubjectKind.Edge, edge.Id,
                EdgeJson(edge.Type, refById[edge.FromEntityId], refById[edge.ToEntityId], edge.Derivation, edge.Confidence), null, at, Actor: options.Actor));
            edgesRemoved++;
        }

        foreach (var ((type, from, to), link) in wantedEdges.OrderBy(kv => kv.Key.Type, StringComparer.Ordinal).ThenBy(kv => kv.Key.Item2).ThenBy(kv => kv.Key.Item3))
        {
            var edge = new Edge
            {
                Id = Guid.CreateVersion7(at),
                Type = type,
                FromEntityId = from,
                ToEntityId = to,
                Derivation = link.Derivation,
                Confidence = link.Confidence.Value,
                Properties = AttributesJson(link.Properties),
                ValidFrom = at,
            };
            db.Edges.Add(edge);
            evidence[(SubjectKind.Edge, edge.Id)] = link.Evidence;
            drafts.Add(new AuditEventDraft(EventTypes.EdgeAdded, SubjectKind.Edge, edge.Id, null,
                EdgeJson(type, link.From, link.To, link.Derivation, link.Confidence.Value), at, Actor: options.Actor));
            edgesAdded++;
        }

        // ---- Grants ---------------------------------------------------------------------------
        var openGrants = await db.Grants.Where(g => g.ValidTo == null && g.ViaEntityId == null).ToListAsync(ct);
        var wantedGrants = links.Grants
            .Where(g => ids.ContainsKey(g.Principal) && ids.ContainsKey(g.Resource))
            .ToDictionary(g => (ids[g.Principal], g.Privilege, ids[g.Resource]));

        foreach (var grant in openGrants)
        {
            if (wantedGrants.Remove((grant.PrincipalId, grant.Privilege, grant.ResourceId), out var kept))
            {
                evidence[(SubjectKind.Grant, grant.Id)] = kept.Evidence;
                continue;
            }

            if (grace.Contains(grant.PrincipalId) || grace.Contains(grant.ResourceId))
            {
                continue;
            }

            grant.ValidTo = at;
            drafts.Add(new AuditEventDraft(EventTypes.GrantRemoved, SubjectKind.Grant, grant.Id,
                GrantJson(refById[grant.PrincipalId], grant.Privilege, refById[grant.ResourceId], grant.Derivation, grant.Confidence), null, at, Actor: options.Actor));
            grantsRemoved++;
        }

        foreach (var ((principal, privilege, resource), link) in wantedGrants.OrderBy(kv => kv.Key.Item1).ThenBy(kv => kv.Key.Privilege, StringComparer.Ordinal).ThenBy(kv => kv.Key.Item3))
        {
            var grant = new AccessGrant
            {
                Id = Guid.CreateVersion7(at),
                PrincipalId = principal,
                Privilege = privilege,
                ResourceId = resource,
                Scope = link.Scope,
                Derivation = link.Derivation,
                Confidence = link.Confidence.Value,
                ValidFrom = at,
            };
            db.Grants.Add(grant);
            evidence[(SubjectKind.Grant, grant.Id)] = link.Evidence;
            drafts.Add(new AuditEventDraft(EventTypes.GrantAdded, SubjectKind.Grant, grant.Id, null,
                GrantJson(link.Principal, privilege, link.Resource, link.Derivation, link.Confidence.Value), at, Actor: options.Actor));
            grantsAdded++;
        }

        // ---- Removals last, after their links have been closed with events ---------------------
        foreach (var row in leaving)
        {
            row.RemovedAt = at;
            string? before = null;
            if (currentVersions.TryGetValue(row.Id, out var version))
            {
                before = StateJson(version.DisplayName, version.Status, version.Attributes);
                version.ValidTo = at;
            }

            drafts.Add(new AuditEventDraft(EventTypes.EntityRemoved, SubjectKind.Entity, row.Id, before, null, at, Actor: options.Actor));
            removed++;
        }

        // ---- Native activity: each source event is recorded once, at the time it happened ---------
        var activityRows = new List<SourceRowRef>();
        if (activities.Count > 0)
        {
            var objects = activities.Select(a => a.Origin.SourceObject.ToString()).Distinct(StringComparer.Ordinal).ToArray();
            var seen = (await (from record in db.SourceRecords.AsNoTracking()
                               join source in db.Sources.AsNoTracking() on record.SourceId equals source.Id
                               where objects.Contains(record.SourceObject)
                               select new { source.Name, record.SourceObject, record.SourceKey })
                    .ToListAsync(ct))
                .Select(r => (r.Name, r.SourceObject, r.SourceKey))
                .ToHashSet();

            foreach (var activity in activities.OrderBy(a => a.OccurredAt).ThenBy(a => a.EventKey, StringComparer.Ordinal))
            {
                if (!ids.TryGetValue(activity.Actor, out var actorId)
                    || !seen.Add((activity.Origin.Source, activity.Origin.SourceObject.ToString(), activity.Origin.RowKey)))
                {
                    continue;
                }

                activityRows.Add(activity.Origin);
                var type = EventTypes.ActivityPrefix + activity.EventType;
                drafts.Add(new AuditEventDraft(
                    type.Length <= 50 ? type : type[..50],
                    SubjectKind.Entity,
                    actorId,
                    null,
                    ActivityJson(activity, actorId, activity.Target is { } target && ids.TryGetValue(target, out var targetId) ? targetId : null),
                    activity.OccurredAt,
                    AuditChannel.Native,
                    Actor: options.Actor));
            }
        }

        await new ProvenanceWriter(db).WriteAsync(evidence, at, ct, activityRows);
        db.ChangeTracker.DetectChanges();
        if (db.ChangeTracker.Entries().Count(e => e.State == EntityState.Added) >= BulkInsertThreshold && db.Database.IsNpgsql())
        {
            await BulkInsert.CopyAddedAsync(db, ct);
        }

        await db.SaveChangesAsync(ct);
        await audit.AppendAsync(drafts, DateTimeOffset.UtcNow, ct);
        await transaction.CommitAsync(ct);

        return new SyncReport(at, added, changed, removed, edgesAdded, edgesRemoved, grantsAdded, grantsRemoved, drafts.Count, activityRows.Count);
    }

    private static string ActivityJson(ResolvedActivity activity, Guid actorId, Guid? targetId) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["event_type"] = activity.EventType,
        ["source"] = activity.Origin.Source,
        ["event_key"] = activity.EventKey,
        ["actor"] = activity.Actor.ToString(),
        ["actor_id"] = actorId,
        ["target"] = activity.Target?.ToString(),
        ["target_id"] = targetId,
        ["details"] = activity.Details,
    });

    private static EntityVersion NewVersion(Guid entityId, ResolvedEntity entity, string attributes, DateTimeOffset at) => new()
    {
        EntityId = entityId,
        DisplayName = entity.DisplayName,
        Status = entity.Status,
        Attributes = attributes,
        ValidFrom = at,
    };

    private static string AttributesJson(IReadOnlyDictionary<string, string?> attributes) =>
        JsonSerializer.Serialize(new SortedDictionary<string, string?>(attributes.ToDictionary(), StringComparer.Ordinal));

    private static string StateJson(string displayName, string? status, string attributesJson) =>
        $"{{\"display_name\":{JsonSerializer.Serialize(displayName)},\"status\":{JsonSerializer.Serialize(status)},\"attributes\":{attributesJson}}}";

    private static string EdgeJson(string type, EntityRef from, EntityRef to, LinkDerivation derivation, double confidence) =>
        JsonSerializer.Serialize(new SortedDictionary<string, object>(StringComparer.Ordinal)
        {
            ["type"] = type,
            ["from"] = from.ToString(),
            ["to"] = to.ToString(),
            ["derivation"] = derivation.ToString(),
            ["confidence"] = Math.Round(confidence, 4).ToString(CultureInfo.InvariantCulture),
        });

    private static string GrantJson(EntityRef principal, string privilege, EntityRef resource, LinkDerivation derivation, double confidence) =>
        JsonSerializer.Serialize(new SortedDictionary<string, object>(StringComparer.Ordinal)
        {
            ["principal"] = principal.ToString(),
            ["privilege"] = privilege,
            ["resource"] = resource.ToString(),
            ["derivation"] = derivation.ToString(),
            ["confidence"] = Math.Round(confidence, 4).ToString(CultureInfo.InvariantCulture),
        });
}

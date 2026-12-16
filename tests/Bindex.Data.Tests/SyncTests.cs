using System.Text.Json;
using Bindex.Core.Model;
using Bindex.Data.Queries;
using Bindex.Data.Store;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Tests;

public class SyncTests
{
    [PostgresFact]
    public async Task FirstSyncRecordsTheWholeEstate()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);

        var report = await new SnapshotApplier(db, new AuditLog(db)).ApplyAsync(identities, links, DemoSnapshots.Day1);

        Assert.Equal(identities.Entities.Count, report.EntitiesAdded);
        Assert.Equal(links.Relationships.Count, report.EdgesAdded);
        Assert.Equal(57, report.GrantsAdded);
        Assert.Equal(0, report.EntitiesRemoved);
        Assert.Equal(report.EntitiesAdded + report.EdgesAdded + report.GrantsAdded, report.AuditEvents);
        Assert.Equal(identities.Entities.Count, await db.Entities.CountAsync());
        Assert.Equal(report.AuditEvents, await db.AuditEvents.CountAsync());
    }

    [PostgresFact]
    public async Task ApplyingTheSameSnapshotAgainChangesNothing()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);
        var applier = new SnapshotApplier(db, new AuditLog(db));
        await applier.ApplyAsync(identities, links, DemoSnapshots.Day1);

        var second = await applier.ApplyAsync(identities, links, DemoSnapshots.Day1.AddHours(1));

        Assert.True(second.NothingChanged);
    }

    [PostgresFact]
    public async Task Day2SyncDetectsExactlyTheGroundTruthChanges()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var applier = new SnapshotApplier(db, new AuditLog(db));
        var (day1, day1Links) = await DemoSnapshots.BuildAsync(day2: false);
        await applier.ApplyAsync(day1, day1Links, DemoSnapshots.Day1);
        var day1Events = await db.AuditEvents.CountAsync();

        var (day2, day2Links) = await DemoSnapshots.BuildAsync(day2: true);
        await applier.ApplyAsync(day2, day2Links, DemoSnapshots.Day2);

        var events = await db.AuditEvents.Where(e => e.Id > day1Events).ToListAsync();
        var keys = await db.Entities.ToDictionaryAsync(e => e.Id, e => (e.Type, e.CanonicalKey));
        var edges = await db.Edges.ToDictionaryAsync(e => e.Id);
        var expected = DemoSnapshots.ExpectedDay2Changes();

        // Devices removed.
        var removedDevices = events.Where(e => e.EventType == "entity_removed").Select(e => keys[e.SubjectId]).ToList();
        Assert.Equal(
            expected.Where(x => x.Change == "entity_removed").Select(x => x.Key).Order(StringComparer.Ordinal),
            removedDevices.Select(k => k.CanonicalKey).Order(StringComparer.Ordinal));

        // People who left: status Active -> Leaver.
        var changedUsers = events.Where(e => e.EventType == "entity_changed").ToList();
        Assert.Equal(
            expected.Where(x => x.Change == "attribute_changed").Select(x => x.Key).Order(StringComparer.Ordinal),
            changedUsers.Select(e => keys[e.SubjectId].CanonicalKey).Order(StringComparer.Ordinal));
        Assert.All(changedUsers, e =>
        {
            Assert.Equal("Active", Status(e.Before));
            Assert.Equal("Leaver", Status(e.After));
        });

        // New hires.
        var addedUsers = events.Where(e => e.EventType == "entity_added" && keys[e.SubjectId].Type == EntityType.User)
            .Select(e => keys[e.SubjectId].CanonicalKey);
        Assert.Equal(
            expected.Where(x => x.Change == "entity_added").Select(x => x.Key).Order(StringComparer.Ordinal),
            addedUsers.Order(StringComparer.Ordinal));

        // Model upgrades: the RUNS edge to the old version closes and one to the new version opens.
        var runsChanges = events
            .Where(e => e.SubjectKind == SubjectKind.Edge && edges[e.SubjectId].Type == "RUNS")
            .GroupBy(e => keys[edges[e.SubjectId].FromEntityId].CanonicalKey)
            .Where(g => g.Any(e => e.EventType == "edge_added"))
            .Select(g => (
                Device: g.Key,
                Before: keys[edges[g.Single(e => e.EventType == "edge_removed").SubjectId].ToEntityId].CanonicalKey,
                After: keys[edges[g.Single(e => e.EventType == "edge_added").SubjectId].ToEntityId].CanonicalKey))
            .OrderBy(x => x.Device, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(
            expected.Where(x => x.Change == "edge_changed").Select(x => (x.Key, x.Before, x.After)).OrderBy(x => x.Key, StringComparer.Ordinal),
            runsChanges);

        // Every other closed edge or grant belongs to a removed device.
        var removedIds = events.Where(e => e.EventType == "entity_removed").Select(e => e.SubjectId).ToHashSet();
        var upgradedDevices = runsChanges.Select(r => r.Device).ToHashSet();
        Assert.All(events.Where(e => e.EventType == "edge_removed").Select(e => edges[e.SubjectId]), edge =>
            Assert.True(removedIds.Contains(edge.FromEntityId) || upgradedDevices.Contains(keys[edge.FromEntityId].CanonicalKey)));
        var grants = await db.Grants.ToDictionaryAsync(g => g.Id);
        Assert.All(events.Where(e => e.EventType == "grant_removed").Select(e => grants[e.SubjectId]), grant =>
            Assert.Contains(grant.ResourceId, removedIds));

        Assert.True((await new AuditLog(db).VerifyAsync()).IsValid);
    }

    [PostgresFact]
    public async Task TheGraphCanBeReadAsItStoodOnDay1()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var applier = new SnapshotApplier(db, new AuditLog(db));
        var (day1, day1Links) = await DemoSnapshots.BuildAsync(day2: false);
        await applier.ApplyAsync(day1, day1Links, DemoSnapshots.Day1);
        var (day2, day2Links) = await DemoSnapshots.BuildAsync(day2: true);
        await applier.ApplyAsync(day2, day2Links, DemoSnapshots.Day2);

        var upgrade = DemoSnapshots.ExpectedDay2Changes().First(x => x.Change == "edge_changed");
        var queries = new GraphQueries(db);
        var deviceId = (await queries.FindEntityIdAsync(EntityType.Device, upgrade.Key))!.Value;

        async Task<string> ModelAt(DateTimeOffset? at)
        {
            var runs = (await queries.GetEdgesAsync(deviceId, at)).Single(e => e.Type == "RUNS");
            return (await queries.GetEntityAsync(runs.ToEntityId, at))!.CanonicalKey;
        }

        Assert.Equal(upgrade.Before, await ModelAt(DemoSnapshots.Day1.AddHours(1)));
        Assert.Equal(upgrade.After, await ModelAt(null));
    }

    [PostgresFact]
    public async Task MissingEntitiesCanBeGivenGraceSyncs()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var applier = new SnapshotApplier(db, new AuditLog(db));
        var options = new SyncOptions(RemoveAfterMissedSyncs: 2);
        var (day1, day1Links) = await DemoSnapshots.BuildAsync(day2: false);
        var (day2, day2Links) = await DemoSnapshots.BuildAsync(day2: true);
        await applier.ApplyAsync(day1, day1Links, DemoSnapshots.Day1, options);

        var first = await applier.ApplyAsync(day2, day2Links, DemoSnapshots.Day2, options);
        var second = await applier.ApplyAsync(day2, day2Links, DemoSnapshots.Day2.AddDays(1), options);

        Assert.Equal(0, first.EntitiesRemoved);
        Assert.Equal(5, second.EntitiesRemoved);
        Assert.Equal(5, await db.Entities.CountAsync(e => e.RemovedAt != null));
    }

    [PostgresFact]
    public async Task TamperingWithTheAuditLogIsDetected()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);
        await new SnapshotApplier(db, new AuditLog(db)).ApplyAsync(identities, links, DemoSnapshots.Day1);
        Assert.True((await new AuditLog(db).VerifyAsync()).IsValid);

        var victim = await db.AuditEvents.OrderBy(e => e.Id).Skip(100).Select(e => e.Id).FirstAsync();
        await db.Database.ExecuteSqlAsync($"UPDATE audit_events SET after = '{{\"display_name\":\"forged\"}}'::jsonb WHERE id = {victim}");

        var result = await new AuditLog(db).VerifyAsync();

        Assert.False(result.IsValid);
        Assert.Equal(victim, result.FirstBrokenEventId);
    }

    [PostgresFact]
    public async Task DeletingAnAuditEventIsDetected()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);
        await new SnapshotApplier(db, new AuditLog(db)).ApplyAsync(identities, links, DemoSnapshots.Day1);

        var victim = await db.AuditEvents.OrderBy(e => e.Id).Skip(10).Select(e => e.Id).FirstAsync();
        await db.Database.ExecuteSqlAsync($"DELETE FROM audit_events WHERE id = {victim}");

        var result = await new AuditLog(db).VerifyAsync();

        Assert.False(result.IsValid);
        Assert.Equal(victim + 1, result.FirstBrokenEventId);
    }

    private static string? Status(string? json) =>
        json is null ? null : JsonDocument.Parse(json).RootElement.GetProperty("status").GetString();
}

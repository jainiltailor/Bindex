using Bindex.Core.Model;
using Bindex.Data.Queries;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Tests;

public class GraphStoreTests
{
    private static readonly DateTimeOffset Day1 = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Day2 = Day1.AddDays(1);
    private static readonly DateTimeOffset Day3 = Day1.AddDays(2);

    [PostgresFact]
    public async Task MigrationsCreateEveryTable()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, await db.Entities.CountAsync());
        Assert.Equal(0, await db.AuditEvents.CountAsync());
    }

    [PostgresFact]
    public async Task EntityRevisionKeepsHistory()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var store = new GraphStore(db);
        var queries = new GraphQueries(db);

        var user = await store.AddEntityAsync(EntityType.User, "ava.shah@example.com", "Ava Shah", Day1, "Active");
        var changed = await store.ReviseEntityAsync(user.Id, "Ava Shah", "Leaver", "{}", Day2);
        var unchanged = await store.ReviseEntityAsync(user.Id, "Ava Shah", "Leaver", "{ }", Day3);

        Assert.True(changed);
        Assert.False(unchanged);
        Assert.Equal("Active", (await queries.GetEntityAsync(user.Id, Day1))!.Status);
        Assert.Equal("Leaver", (await queries.GetEntityAsync(user.Id, Day2))!.Status);
        Assert.Equal("Leaver", (await queries.GetEntityAsync(user.Id))!.Status);
        Assert.Null(await queries.GetEntityAsync(user.Id, Day1.AddHours(-1)));
        Assert.Equal(2, await db.EntityVersions.CountAsync(v => v.EntityId == user.Id));
    }

    [PostgresFact]
    public async Task EdgesAreReadAsOfAMoment()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var store = new GraphStore(db);
        var queries = new GraphQueries(db);

        var camera = await store.AddEntityAsync(EntityType.Device, "00163e000001", "CAM-001", Day1);
        var v32 = await store.AddEntityAsync(EntityType.Application, "person-detection@3.2", "person-detection 3.2", Day1);
        var v33 = await store.AddEntityAsync(EntityType.Application, "person-detection@3.3", "person-detection 3.3", Day1);

        await store.OpenEdgeAsync("RUNS", camera.Id, v32.Id, LinkDerivation.Implied, Confidence.Certain, Day1);
        await store.CloseEdgeAsync("RUNS", camera.Id, v32.Id, Day2);
        await store.OpenEdgeAsync("RUNS", camera.Id, v33.Id, LinkDerivation.Implied, Confidence.Certain, Day2);

        var before = await queries.GetEdgesAsync(camera.Id, Day1.AddHours(1));
        var after = await queries.GetEdgesAsync(camera.Id);

        Assert.Equal(v32.Id, Assert.Single(before).ToEntityId);
        Assert.Equal(v33.Id, Assert.Single(after).ToEntityId);
    }

    [PostgresFact]
    public async Task OpeningTheSameEdgeTwiceIsIdempotent()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var store = new GraphStore(db);

        var user = await store.AddEntityAsync(EntityType.User, "u@example.com", "U", Day1);
        var camera = await store.AddEntityAsync(EntityType.Device, "00163e000002", "CAM-002", Day1);

        var first = await store.OpenEdgeAsync("ASSIGNED_TO", camera.Id, user.Id, LinkDerivation.Implied, Confidence.Certain, Day1);
        var second = await store.OpenEdgeAsync("ASSIGNED_TO", camera.Id, user.Id, LinkDerivation.Implied, Confidence.Certain, Day2);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await db.Edges.CountAsync());
    }

    [PostgresFact]
    public async Task GrantsUniqueEvenWithoutVia()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var store = new GraphStore(db);
        var queries = new GraphQueries(db);

        var user = await store.AddEntityAsync(EntityType.User, "op@example.com", "Op", Day1);
        var camera = await store.AddEntityAsync(EntityType.Device, "00163e000003", "CAM-003", Day1);

        await store.OpenGrantAsync(user.Id, "configure", camera.Id, LinkDerivation.Explicit, Confidence.Certain, Day1);
        await store.OpenGrantAsync(user.Id, "configure", camera.Id, LinkDerivation.Explicit, Confidence.Certain, Day2);
        Assert.Single(await queries.GetGrantsAsync(camera.Id));

        Assert.True(await store.CloseGrantAsync(user.Id, "configure", camera.Id, null, Day3));
        Assert.Empty(await queries.GetGrantsAsync(camera.Id));
        Assert.Single(await queries.GetGrantsAsync(camera.Id, Day2));
    }

    [PostgresFact]
    public async Task RemovingAnEntityClosesItsEdgesAndGrants()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var store = new GraphStore(db);
        var queries = new GraphQueries(db);

        var user = await store.AddEntityAsync(EntityType.User, "x@example.com", "X", Day1);
        var camera = await store.AddEntityAsync(EntityType.Device, "00163e000004", "CAM-004", Day1);
        await store.OpenEdgeAsync("ASSIGNED_TO", camera.Id, user.Id, LinkDerivation.Implied, Confidence.Certain, Day1);
        await store.OpenGrantAsync(user.Id, "view", camera.Id, LinkDerivation.Explicit, Confidence.Certain, Day1);

        await store.MarkRemovedAsync(camera.Id, Day2);

        Assert.Null(await queries.GetEntityAsync(camera.Id));
        Assert.NotNull(await queries.GetEntityAsync(camera.Id, Day1));
        Assert.Empty(await queries.GetEdgesAsync(user.Id));
        Assert.Empty(await queries.GetGrantsAsync(user.Id));
        Assert.Single(await queries.GetEdgesAsync(user.Id, Day1));
    }

    [PostgresFact]
    public async Task NeighbourhoodWalksHopsAndRespectsTheNodeCap()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var store = new GraphStore(db);
        var queries = new GraphQueries(db);

        var user = await store.AddEntityAsync(EntityType.User, "hub@example.com", "Hub", Day1);
        var app = await store.AddEntityAsync(EntityType.Application, "crowd-density@2.0", "crowd-density 2.0", Day1);
        for (var i = 0; i < 5; i++)
        {
            var camera = await store.AddEntityAsync(EntityType.Device, $"00163e00010{i}", $"CAM-10{i}", Day1);
            await store.OpenEdgeAsync("ASSIGNED_TO", camera.Id, user.Id, LinkDerivation.Implied, Confidence.Certain, Day1);
            await store.OpenEdgeAsync("RUNS", camera.Id, app.Id, LinkDerivation.Implied, Confidence.Certain, Day1);
        }

        var oneHop = await queries.GetNeighbourhoodAsync(user.Id, depth: 1);
        var twoHops = await queries.GetNeighbourhoodAsync(user.Id, depth: 2);
        var capped = await queries.GetNeighbourhoodAsync(user.Id, depth: 2, maxNodes: 3);

        Assert.Equal(6, oneHop.Nodes.Count);
        Assert.Equal(5, oneHop.Edges.Count);
        Assert.Equal(7, twoHops.Nodes.Count);
        Assert.Equal(10, twoHops.Edges.Count);
        Assert.True(capped.Truncated);
        Assert.Equal(3, capped.Nodes.Count);
    }

    [PostgresFact]
    public async Task SourceRecordsAreUniquePerSourceObjectAndKey()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var store = new GraphStore(db);

        var source = await store.EnsureSourceAsync("camera-ops", "sqlserver", Day1);
        var again = await store.EnsureSourceAsync("camera-ops", "sqlserver", Day2);
        Assert.Equal(source.Id, again.Id);

        db.SourceRecords.Add(new SourceRecord { Id = Guid.NewGuid(), SourceId = source.Id, SourceObject = "cam.Cameras", SourceKey = "1", RowHash = "a", ExtractedAt = Day1 });
        await db.SaveChangesAsync();
        db.SourceRecords.Add(new SourceRecord { Id = Guid.NewGuid(), SourceId = source.Id, SourceObject = "cam.Cameras", SourceKey = "1", RowHash = "b", ExtractedAt = Day2 });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
}

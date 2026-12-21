using Bindex.Connectors;
using Bindex.Core.Mapping;
using Bindex.Core.Model;
using Bindex.Core.Resolution;
using Bindex.Data.Queries;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Tests;

public class ActivitySyncTests
{
    private const string Mapping = """
        version: 1
        source: signins
        entities:
          - type: User
            from: people
            key: lower(email)
          - type: Device
            from: devices
            key: norm_mac(mac)
            match:
              hostname: lower(hostname)
        activity:
          - from_object: logins
            key: event_id
            occurred_at: at
            event_type: "'sign_in'"
            actor: { type: User, key: lower(user) }
            target: { type: Device, match: { hostname: lower(host) } }
        """;

    private static readonly DateTime Start = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);

    [PostgresFact]
    public async Task RecordsEachActivityOnceAndInfersUses()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var applier = new SnapshotApplier(db, new AuditLog(db));

        var first = await applier.ApplyAsync(await SnapshotAsync(days: 6), new DateTimeOffset(Start.AddDays(7)));
        var again = await applier.ApplyAsync(await SnapshotAsync(days: 6), new DateTimeOffset(Start.AddDays(7).AddHours(1)));
        var more = await applier.ApplyAsync(await SnapshotAsync(days: 7), new DateTimeOffset(Start.AddDays(8)));

        Assert.Equal(6, first.ActivityEvents);
        Assert.Equal(0, again.ActivityEvents);
        Assert.True(again.NothingChanged);
        Assert.Equal(1, more.ActivityEvents);

        var native = await db.AuditEvents.Where(e => e.Channel == AuditChannel.Native).OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(7, native.Count);
        Assert.All(native, e => Assert.Equal("activity:sign_in", e.EventType));
        Assert.Equal(new DateTimeOffset(Start), native[0].OccurredAt);
        Assert.Contains("\"target\":\"Device:00163e000001\"", native[0].After, StringComparison.Ordinal);

        var uses = await db.Edges.SingleAsync(e => e.Type == ActivityInferenceOptions.UsesType && e.ValidTo == null);
        Assert.Equal(LinkDerivation.Inferred, uses.Derivation);
        Assert.Equal(0.8, uses.Confidence, 3);
        Assert.True((await new AuditLog(db).VerifyAsync()).IsValid);

        // Activity shows on both sides, newest first, and stays out of the change timeline.
        var queries = new AuditQueries(db);
        var ann = await db.Entities.SingleAsync(e => e.Type == EntityType.User);
        var laptop = await db.Entities.SingleAsync(e => e.Type == EntityType.Device);
        var mine = await queries.ActivityAsync(ann.Id);
        var its = await queries.ActivityAsync(laptop.Id, limit: 3);
        Assert.Equal(7, mine.Count);
        Assert.All(mine, a => Assert.Equal("actor", a.Role));
        Assert.Equal("sign_in", mine[0].EventType);
        Assert.Equal(new DateTimeOffset(Start.AddDays(6)), mine[0].OccurredAt);
        Assert.Equal(laptop.Id, mine[0].TargetId);
        Assert.Equal("signins", mine[0].Source);
        Assert.Equal(3, its.Count);
        Assert.All(its, a => Assert.Equal("target", a.Role));
        Assert.Equal(ann.Id, its[0].ActorId);
        Assert.NotNull(its[0].ActorName);
        Assert.DoesNotContain(await queries.TimelineAsync(ann.Id), e => e.EventType.StartsWith("activity:", StringComparison.Ordinal));
    }

    private static async Task<ResolvedSnapshot> SnapshotAsync(int days)
    {
        var mapping = MappingLoader.Load(Mapping).Mapping!;
        var rows = new List<SourceRow>
        {
            Row("people", "email", ("email", "ann@example.com")),
            Row("devices", "mac", ("mac", "00:16:3e:00:00:01"), ("hostname", "LAPTOP-1")),
        };
        for (var day = 0; day < days; day++)
        {
            rows.Add(Row("logins", "event_id", ("event_id", $"e{day}"), ("user", "ann@example.com"), ("host", "laptop-1"), ("at", Start.AddDays(day))));
        }

        var output = await MappingEngine.ApplyAllAsync(mapping, Async(rows));
        return SnapshotResolver.Resolve([output]);
    }

    private static SourceRow Row(string table, string key, params (string Name, object? Value)[] values)
    {
        var all = values.ToDictionary(v => v.Name, v => v.Value);
        return new SourceRow(new SourceObjectRef(null, table), new Dictionary<string, object?> { [key] = all[key] }, all);
    }

    private static async IAsyncEnumerable<SourceRow> Async(IEnumerable<SourceRow> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }
}

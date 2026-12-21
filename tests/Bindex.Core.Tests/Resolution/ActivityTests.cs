using Bindex.Connectors;
using Bindex.Core.Mapping;
using Bindex.Core.Model;
using Bindex.Core.Resolution;

namespace Bindex.Core.Tests.Resolution;

public class ActivityTests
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
            details:
              result: result
        """;

    private static readonly DateTime Start = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void MapsActivityRowsAndReportsIncompleteOnes()
    {
        var mapping = Load();
        var good = MappingEngine.Apply(mapping, Login("e1", "ANN@EXAMPLE.COM", "LAPTOP-1", Start));
        var noTime = MappingEngine.Apply(mapping, Login("e2", "ann@example.com", "laptop-1", null));

        var activity = Assert.Single(good.AllActivities);
        Assert.Equal("e1", activity.EventKey);
        Assert.Equal("sign_in", activity.EventType);
        Assert.Equal(new DateTimeOffset(Start), activity.OccurredAt);
        Assert.Equal(new EndpointValue(EntityType.User, null, "ann@example.com"), activity.Actor);
        Assert.Equal("ok", activity.Details["result"]);
        Assert.Equal("e1", activity.Origin.RowKey);
        Assert.Empty(noTime.AllActivities);
        Assert.Single(noTime.Issues);
    }

    [Fact]
    public async Task InfersUsesFromActivityOnEnoughDistinctDays()
    {
        var mapping = Load();
        var rows = new List<SourceRow>
        {
            Person("ann@example.com"), Person("bo@example.com"),
            Device("00:16:3e:00:00:01", "LAPTOP-1"), Device("00:16:3e:00:00:02", "LAPTOP-2"),
        };

        // Ann signs in to laptop 1 on six distinct days (twice on one of them); Bo signs in to laptop 2 on four days.
        for (var day = 0; day < 6; day++)
        {
            rows.Add(Login($"a{day}", "ann@example.com", "laptop-1", Start.AddDays(day)));
        }

        rows.Add(Login("a-extra", "ann@example.com", "laptop-1", Start.AddDays(2).AddHours(3)));
        for (var day = 0; day < 4; day++)
        {
            rows.Add(Login($"b{day}", "bo@example.com", "laptop-2", Start.AddDays(day)));
        }

        // An event for someone nobody knows goes to review.
        rows.Add(Login("x1", "ghost@example.com", "laptop-1", Start));

        var output = await MappingEngine.ApplyAllAsync(mapping, Async(rows));
        var snapshot = SnapshotResolver.Resolve([output]);

        Assert.Equal(11, snapshot.AllActivities.Count);
        var uses = Assert.Single(snapshot.Links.Relationships, r => r.Type == ActivityInferenceOptions.UsesType);
        Assert.Equal("ann@example.com", uses.From.Key);
        Assert.Equal("00163e000001", uses.To.Key);
        Assert.Equal(LinkDerivation.Inferred, uses.Derivation);
        Assert.Equal(ActivityInferenceOptions.Confidence, uses.Confidence);
        Assert.Equal(7, uses.Evidence.Count);
        Assert.Contains(snapshot.Links.Review, r => r.Description.Contains("ghost@example.com", StringComparison.Ordinal));
    }

    [Fact]
    public void OnlyRecentActivityCounts()
    {
        var actor = new EntityRef(EntityType.User, "ann@example.com");
        var target = new EntityRef(EntityType.Device, "00163e000001");
        var origin = new SourceRowRef("signins", new SourceObjectRef(null, "logins"), "k");
        var old = Enumerable.Range(0, 5).Select(d => Activity(actor, target, origin, Start.AddDays(-90 + d)));
        var recent = Activity(actor, target, origin, Start);

        Assert.Empty(ActivityResolver.InferUses([.. old, recent]));
        Assert.Single(ActivityResolver.InferUses([.. old, recent], new ActivityInferenceOptions(WindowDays: 120)));
    }

    private static ResolvedActivity Activity(EntityRef actor, EntityRef target, SourceRowRef origin, DateTime at) =>
        new(Guid.NewGuid().ToString("N"), new DateTimeOffset(at), "sign_in", actor, target, new Dictionary<string, string?>(), origin);

    private static CompiledMapping Load()
    {
        var result = MappingLoader.Load(Mapping);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        return result.Mapping!;
    }

    private static SourceRow Login(string id, string user, string host, DateTime? at) =>
        new(new SourceObjectRef(null, "logins"), new Dictionary<string, object?> { ["event_id"] = id },
            new Dictionary<string, object?> { ["event_id"] = id, ["user"] = user, ["host"] = host, ["at"] = at, ["result"] = "ok" });

    private static SourceRow Person(string email) =>
        new(new SourceObjectRef(null, "people"), new Dictionary<string, object?> { ["email"] = email }, new Dictionary<string, object?> { ["email"] = email });

    private static SourceRow Device(string mac, string hostname) =>
        new(new SourceObjectRef(null, "devices"), new Dictionary<string, object?> { ["mac"] = mac },
            new Dictionary<string, object?> { ["mac"] = mac, ["hostname"] = hostname });

    private static async IAsyncEnumerable<SourceRow> Async(IEnumerable<SourceRow> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }
}

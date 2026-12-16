using Bindex.Connectors;
using Bindex.Connectors.Csv;
using Bindex.Core.Mapping;
using Bindex.Core.Model;

namespace Bindex.Core.Tests.Mapping;

public class MappingEngineTests
{
    [Fact]
    public async Task CameraMappingProducesDevicesModelsAndLinks()
    {
        var output = await MappingEngine.ApplyAllAsync(DemoFiles.Load("camera_ops.yaml"), DemoFiles.AsAsync(DemoFiles.CameraRows()));

        Assert.Empty(output.Issues);
        var devices = output.Entities.Where(e => e.Type == EntityType.Device).ToList();
        Assert.Equal(507, devices.Count);                                // one per row
        Assert.Equal(503, devices.Select(d => d.Key).Distinct().Count()); // re-registrations share a MAC
        Assert.Equal(6, output.Entities.Where(e => e.Type == EntityType.Application).Select(e => e.Key).Distinct().Count());
        Assert.Equal(4, output.Entities.Where(e => e.Type == EntityType.Resource).Select(e => e.Key).Distinct().Count());
        Assert.All(devices, d => Assert.Matches("^[0-9a-f]{12}$", d.Key));
        Assert.All(devices, d => Assert.Matches("^VC-[0-9]{6}$", d.MatchKeys["serial"]));

        var assigned = output.Relationships.Where(r => r.Type == "ASSIGNED_TO").ToList();
        Assert.All(assigned, r => Assert.Equal(r.To.Value, r.To.Value.Trim().ToLowerInvariant()));
        Assert.Equal(503, output.Relationships.Where(r => r.Type == "RUNS").Select(r => (r.From.Value, r.To.Value)).Distinct().Count());
    }

    [Fact]
    public async Task CameraLinksMatchTheGroundTruth()
    {
        var output = await MappingEngine.ApplyAllAsync(DemoFiles.Load("camera_ops.yaml"), DemoFiles.AsAsync(DemoFiles.CameraRows()));
        var truth = GroundTruth("ASSIGNED_TO").Concat(GroundTruth("RUNS")).Concat(GroundTruth("LOCATED_AT")).ToHashSet();

        var mapped = output.Relationships.Select(r => (r.Type, r.From.Value, r.To.Value)).ToHashSet();

        Assert.Equal(truth, mapped);
    }

    [Fact]
    public async Task HrMappingProducesUsersWithLoginMatchKeys()
    {
        var csv = new CsvConnector(new CsvConnectorOptions(DemoFiles.HrExportPath, ["employee_id"]));
        var rows = csv.ExtractSnapshotAsync(csv.ObjectRef, new ExtractOptions(), CancellationToken.None);

        var output = await MappingEngine.ApplyAllAsync(DemoFiles.Load("hr_export.yaml"), rows);

        Assert.Empty(output.Issues);
        Assert.Equal(200, output.Entities.Count);
        Assert.All(output.Entities, u => Assert.Equal(u.Key, u.Key.ToLowerInvariant()));
        Assert.All(output.Entities, u => Assert.StartsWith("CORP\\", u.MatchKeys["login"], StringComparison.Ordinal));
        Assert.Contains(output.Entities, u => u.Status == "Leaver");
        Assert.Equal("Site Operations", output.Entities[0].Attributes["department"]);
    }

    [Fact]
    public async Task AccessControlMappingProducesGroupsMembershipsAndGrants()
    {
        var output = await MappingEngine.ApplyAllAsync(DemoFiles.Load("access_control.yaml"), DemoFiles.AsAsync(DemoFiles.AccessControlRows()));

        Assert.Empty(output.Issues);
        Assert.Equal(9, output.Entities.Count(e => e.Type == EntityType.Group));
        Assert.Equal(5, output.Entities.Where(e => e.Type == EntityType.Resource).Select(e => e.Key).Distinct().Count());
        Assert.Equal(DemoFiles.Estate.Grants.Count, output.Grants.Count);
        Assert.Equal(301 + 5, output.Relationships.Count); // memberships + nested groups (top-level groups have no parent)

        var userGrant = output.Grants.First(g => g.Principal.Type == EntityType.User);
        Assert.Equal("login", userGrant.Principal.MatchName);
        Assert.Equal(userGrant.Principal.Value, userGrant.Principal.Value.ToUpperInvariant());
        Assert.Equal("serial", userGrant.Resource.MatchName);
        Assert.Matches("^VC-[0-9]{6}$", userGrant.Resource.Value);
    }

    [Fact]
    public void BadRowsBecomeIssuesNotExceptions()
    {
        var mapping = MappingLoader.Load("""
            source: x
            entities:
              - type: User
                from: people
                key: norm_email(email)
                status: "score > 3 ? 'high' : 'low'"
            """).Mapping!;
        var row = new SourceRow(new SourceObjectRef(null, "people"),
            new Dictionary<string, object?> { ["id"] = 7 },
            new Dictionary<string, object?> { ["email"] = "a@b.com", ["score"] = null });
        var noKey = new SourceRow(new SourceObjectRef(null, "people"),
            new Dictionary<string, object?> { ["id"] = 8 },
            new Dictionary<string, object?> { ["email"] = "not-an-email", ["score"] = 1 });

        var first = MappingEngine.Apply(mapping, row);
        var second = MappingEngine.Apply(mapping, noKey);

        Assert.Empty(first.Entities);
        Assert.Equal("7", Assert.Single(first.Issues).Origin.RowKey);
        Assert.Contains("empty", Assert.Single(second.Issues).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WhereFiltersRows()
    {
        var mapping = MappingLoader.Load("""
            source: x
            entities:
              - type: Device
                from: kit
                key: serial
                where: kind == 'camera'
            """).Mapping!;

        SourceRow Row(string kind) => new(new SourceObjectRef(null, "kit"), new Dictionary<string, object?>(),
            new Dictionary<string, object?> { ["serial"] = "S1", ["kind"] = kind });

        Assert.Single(MappingEngine.Apply(mapping, Row("camera")).Entities);
        Assert.Empty(MappingEngine.Apply(mapping, Row("printer")).Entities);
    }

    private static IEnumerable<(string, string, string)> GroundTruth(string type) =>
        Bindex.DemoEstate.Writers.GroundTruthLinks(DemoFiles.Estate)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(l => l.Split(','))
            .Where(p => p[0] == type)
            .Select(p => (p[0], p[2], p[4]));
}

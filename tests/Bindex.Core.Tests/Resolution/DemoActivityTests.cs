using Bindex.Connectors;
using Bindex.Connectors.Csv;
using Bindex.Core.Mapping;
using Bindex.Core.Model;
using Bindex.Core.Resolution;
using Bindex.Core.Tests.Mapping;
using Bindex.DemoEstate;

namespace Bindex.Core.Tests.Resolution;

public class DemoActivityTests
{
    private static readonly Lazy<Task<ResolvedSnapshot>> Snapshot = new(ResolveAsync);

    [Fact]
    public async Task EveryConsoleSignInResolvesToAUserAndADevice()
    {
        var snapshot = await Snapshot.Value;

        Assert.Equal(DemoFiles.Estate.Sessions.Count, snapshot.AllActivities.Count);
        Assert.All(snapshot.AllActivities, a =>
        {
            Assert.Equal(EntityType.User, a.Actor.Type);
            Assert.NotNull(a.Target);
            Assert.Equal(EntityType.Device, a.Target.Type);
        });
        Assert.DoesNotContain(snapshot.Links.Review, r => r.Kind.Contains("endpoint", StringComparison.Ordinal) && r.Description.Contains("console_sign_in", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InferredUsesLinksMatchTheSignInHistoryExactly()
    {
        var snapshot = await Snapshot.Value;
        var estate = DemoFiles.Estate;
        var macBySerial = estate.Cameras.GroupBy(c => c.Serial, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Mac, StringComparer.Ordinal);

        var newest = estate.Sessions.Max(s => s.StartedAt);
        var expected = estate.Sessions
            .Where(s => s.StartedAt > newest.AddDays(-30))
            .GroupBy(s => (s.OperatorEmail, Mac: macBySerial[s.Serial]))
            .Where(g => g.Select(s => DateOnly.FromDateTime(s.StartedAt)).Distinct().Count() >= 5)
            .Select(g => $"{g.Key.OperatorEmail}|{g.Key.Mac}")
            .Order(StringComparer.Ordinal)
            .ToList();

        var actual = snapshot.Links.Relationships
            .Where(r => r.Type == ActivityInferenceOptions.UsesType)
            .Select(r => $"{r.From.Key}|{r.To.Key}")
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
        Assert.All(snapshot.Links.Relationships.Where(r => r.Type == ActivityInferenceOptions.UsesType), r =>
        {
            Assert.Equal(LinkDerivation.Inferred, r.Derivation);
            Assert.NotEmpty(r.Evidence);
        });
    }

    [Fact]
    public async Task FindsRegularUseOfCamerasNobodyAssigned()
    {
        var snapshot = await Snapshot.Value;
        var assigned = DemoFiles.Estate.Cameras
            .Where(c => c.OperatorEmail is not null)
            .Select(c => $"{c.OperatorEmail}|{c.Mac}")
            .ToHashSet(StringComparer.Ordinal);

        var unassignedUse = snapshot.Links.Relationships
            .Where(r => r.Type == ActivityInferenceOptions.UsesType)
            .Count(r => !assigned.Contains($"{r.From.Key}|{r.To.Key}"));

        Assert.True(unassignedUse >= 5, $"expected at least 5 inferred USES links without an assignment, found {unassignedUse}");
    }

    private static async Task<ResolvedSnapshot> ResolveAsync()
    {
        var csv = new CsvConnector(new CsvConnectorOptions(DemoFiles.HrExportPath, ["employee_id"]));
        var mapped = new[]
        {
            await MappingEngine.ApplyAllAsync(DemoFiles.Load("hr_export.yaml"), csv.ExtractSnapshotAsync(csv.ObjectRef, new ExtractOptions(), CancellationToken.None)),
            await MappingEngine.ApplyAllAsync(DemoFiles.Load("camera_ops.yaml"), DemoFiles.AsAsync(DemoRows.CameraOps(DemoFiles.Estate))),
            await MappingEngine.ApplyAllAsync(DemoFiles.Load("access_control.yaml"), DemoFiles.AsAsync(DemoFiles.AccessControlRows())),
        };

        return SnapshotResolver.Resolve(mapped, DemoPipeline.Policy);
    }
}

using Bindex.Core.Mapping;
using Bindex.Core.Resolution;
using Bindex.Data.Sync;
using Bindex.DemoEstate;
using Bindex.Pipeline;

namespace Bindex.Api.Demo;

/// <summary>
/// Loads the built-in demo estate through the real pipeline (map, resolve, sync), for demos and evaluation.
/// Enabled only when Bindex:Demo:Enabled is true.
/// </summary>
public static class DemoSync
{
    public static readonly DateTimeOffset Day1 = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Day2 = Day1.AddDays(1);

    private static readonly SurvivorshipPolicy Policy = new() { SourcePriority = ["hr_export", "camera_ops", "access_control"] };

    public static RouteGroupBuilder MapDemoEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/demo/sync", async (int? day, SnapshotApplier applier, ReviewTracker review, PolicyAlerts policies, CancellationToken ct) =>
        {
            var d = day ?? 1;
            if (d is not (1 or 2))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["day"] = ["day must be 1 or 2."] });
            }

            var snapshot = await BuildAsync(d == 2, ct);
            var at = d == 2 ? Day2 : Day1;
            var report = await applier.ApplyAsync(snapshot.Identities, snapshot.Links, at, new SyncOptions(Actor: "demo"), ct);
            await review.RecordAsync(ReviewTracker.FromSnapshot(snapshot), at, ct);
            var findings = await policies.EvaluateAndAlertAsync(at, ct);
            return Results.Ok(new { report, newFindings = findings.New.Count, review = snapshot.Links.Review.Count, conflicts = snapshot.Identities.Conflicts.Count, mappingIssues = snapshot.MappingIssues.Count });
        }).WithTags("Demo").WithName("SyncDemoEstate");

        return api;
    }

    public static async Task<ResolvedSnapshot> BuildAsync(bool day2, CancellationToken ct)
    {
        var estate = new EstateGenerator(new GeneratorOptions()).Generate();
        var outputs = new List<MappingOutput>
        {
            await MappingEngine.ApplyAllAsync(Load("hr_export.yaml"), DemoRows.AsAsync(DemoRows.HrExport(estate, day2)), ct),
            await MappingEngine.ApplyAllAsync(Load("camera_ops.yaml"), DemoRows.AsAsync(DemoRows.Cameras(estate, day2)), ct),
            await MappingEngine.ApplyAllAsync(Load("access_control.yaml"), DemoRows.AsAsync(DemoRows.AccessControl(estate)), ct),
        };

        return SnapshotResolver.Resolve(outputs, Policy);
    }

    private static CompiledMapping Load(string name)
    {
        var result = MappingLoader.Load(DemoRows.MappingYaml(name));
        return result.Mapping ?? throw new InvalidOperationException($"Demo mapping {name} is invalid: {string.Join("; ", result.Errors)}");
    }
}

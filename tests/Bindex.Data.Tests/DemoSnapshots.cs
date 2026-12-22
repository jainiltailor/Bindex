using Bindex.Connectors;
using Bindex.Connectors.Csv;
using Bindex.Core.Mapping;
using Bindex.Core.Resolution;
using Bindex.DemoEstate;

namespace Bindex.Data.Tests;

/// <summary>The demo estate mapped and resolved as it stands on day 1 and on day 2.</summary>
internal static class DemoSnapshots
{
    public static readonly Estate Estate = new EstateGenerator(new GeneratorOptions()).Generate();
    public static readonly DateTimeOffset Day1 = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Day2 = Day1.AddDays(1);

    private static readonly SurvivorshipPolicy Policy = new() { SourcePriority = ["hr_export", "camera_ops", "access_control"] };

    public static async Task<(IdentityResolution Identities, LinkResolution Links)> BuildAsync(bool day2)
    {
        var hr = new CsvConnector(new CsvConnectorOptions(PathOf(day2 ? "hr_export_day2.csv" : "hr_export.csv"), ["employee_id"]));
        var mapped = new[]
        {
            await MappingEngine.ApplyAllAsync(Load("hr_export.yaml"), RenameObject(hr.ExtractSnapshotAsync(hr.ObjectRef, new ExtractOptions(), CancellationToken.None))),
            await MappingEngine.ApplyAllAsync(Load("camera_ops.yaml"), DemoRows.AsAsync(DemoRows.Cameras(Estate, day2))),
            await MappingEngine.ApplyAllAsync(Load("access_control.yaml"), DemoRows.AsAsync(DemoRows.AccessControl(Estate))),
        };

        var identities = IdentityResolver.Resolve(mapped.SelectMany(m => m.Entities), Policy);
        var links = new LinkResolver(identities).Resolve(mapped.SelectMany(m => m.Relationships), mapped.SelectMany(m => m.Grants));
        return (identities, links);
    }

    /// <summary>Like <see cref="BuildAsync"/>, but also maps the camera console sign-ins as activity.</summary>
    public static async Task<ResolvedSnapshot> BuildWithActivityAsync(bool day2)
    {
        var hr = new CsvConnector(new CsvConnectorOptions(PathOf(day2 ? "hr_export_day2.csv" : "hr_export.csv"), ["employee_id"]));
        var mapped = new[]
        {
            await MappingEngine.ApplyAllAsync(Load("hr_export.yaml"), RenameObject(hr.ExtractSnapshotAsync(hr.ObjectRef, new ExtractOptions(), CancellationToken.None))),
            await MappingEngine.ApplyAllAsync(Load("camera_ops.yaml"), DemoRows.AsAsync(DemoRows.CameraOps(Estate, day2))),
            await MappingEngine.ApplyAllAsync(Load("access_control.yaml"), DemoRows.AsAsync(DemoRows.AccessControl(Estate))),
        };

        return SnapshotResolver.Resolve(mapped, Policy);
    }

    /// <summary>The day-2 file is the same export on a later day, so it keeps the object name "hr_export".</summary>
    private static async IAsyncEnumerable<SourceRow> RenameObject(IAsyncEnumerable<SourceRow> rows)
    {
        await foreach (var row in rows)
        {
            yield return row with { Source = new SourceObjectRef(null, "hr_export") };
        }
    }

    private static CompiledMapping Load(string name)
    {
        var result = MappingLoader.Load(File.ReadAllText(PathOf(Path.Combine("mappings", name))));
        Assert.True(result.Succeeded, string.Join("\n", result.Errors));
        return result.Mapping!;
    }

    private static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    /// <summary>Rows of ground_truth_day2_changes.csv as (change_type, entity_type, key, before, after).</summary>
    public static IReadOnlyList<(string Change, string Type, string Key, string Before, string After)> ExpectedDay2Changes() =>
        Writers.GroundTruthDay2Changes(Estate)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(l => l.Split(','))
            .Select(p => (p[0], p[1], p[2], p[3], p[4]))
            .ToList();
}

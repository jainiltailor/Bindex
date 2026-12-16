using Bindex.Connectors;
using Bindex.Connectors.Csv;
using Bindex.Core.Mapping;
using Bindex.Core.Resolution;
using Bindex.Core.Tests.Mapping;

namespace Bindex.Core.Tests.Resolution;

/// <summary>Maps all three demo sources and resolves them, once per test run.</summary>
internal static class DemoPipeline
{
    public static readonly SurvivorshipPolicy Policy = new() { SourcePriority = ["hr_export", "camera_ops", "access_control"] };

    private static readonly Lazy<Task<(IdentityResolution Identities, LinkResolution Links, MappingOutput[] Mapped)>> Result = new(RunAsync);

    public static Task<(IdentityResolution Identities, LinkResolution Links, MappingOutput[] Mapped)> GetAsync() => Result.Value;

    private static async Task<(IdentityResolution, LinkResolution, MappingOutput[])> RunAsync()
    {
        var csv = new CsvConnector(new CsvConnectorOptions(DemoFiles.HrExportPath, ["employee_id"]));
        var mapped = new[]
        {
            await MappingEngine.ApplyAllAsync(DemoFiles.Load("hr_export.yaml"), csv.ExtractSnapshotAsync(csv.ObjectRef, new ExtractOptions(), CancellationToken.None)),
            await MappingEngine.ApplyAllAsync(DemoFiles.Load("camera_ops.yaml"), DemoFiles.AsAsync(DemoFiles.CameraRows())),
            await MappingEngine.ApplyAllAsync(DemoFiles.Load("access_control.yaml"), DemoFiles.AsAsync(DemoFiles.AccessControlRows())),
        };

        var identities = IdentityResolver.Resolve(mapped.SelectMany(m => m.Entities), Policy);
        var links = new LinkResolver(identities).Resolve(mapped.SelectMany(m => m.Relationships), mapped.SelectMany(m => m.Grants));
        return (identities, links, mapped);
    }
}

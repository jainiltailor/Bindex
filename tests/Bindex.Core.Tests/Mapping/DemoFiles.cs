using Bindex.Connectors;
using Bindex.Core.Mapping;
using Bindex.DemoEstate;

namespace Bindex.Core.Tests.Mapping;

/// <summary>The demo mapping files and the demo estate rows they apply to.</summary>
internal static class DemoFiles
{
    public static readonly Estate Estate = new EstateGenerator(new GeneratorOptions()).Generate();

    public static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "mappings", name));

    public static CompiledMapping Load(string name)
    {
        var result = MappingLoader.Load(Read(name));
        Assert.True(result.Succeeded, string.Join("\n", result.Errors));
        return result.Mapping!;
    }

    public static string HrExportPath => Path.Combine(AppContext.BaseDirectory, "TestData", "hr_export.csv");

    public static IEnumerable<SourceRow> CameraRows() => DemoRows.Cameras(Estate);

    public static IEnumerable<SourceRow> AccessControlRows() => DemoRows.AccessControl(Estate);

    public static IAsyncEnumerable<SourceRow> AsAsync(IEnumerable<SourceRow> rows) => DemoRows.AsAsync(rows);
}

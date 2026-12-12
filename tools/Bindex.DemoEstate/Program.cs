using System.Globalization;
using Bindex.DemoEstate;

// Generates the synthetic demo estate.
// Usage: dotnet run --project tools/Bindex.DemoEstate -- [--out <directory>] [--seed <number>]

var outDir = Path.Combine("samples", "demo-estate", "data");
var seed = 42;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--out" when i + 1 < args.Length:
            outDir = args[++i];
            break;
        case "--seed" when i + 1 < args.Length:
            seed = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        default:
            await Console.Error.WriteLineAsync($"Unknown argument: {args[i]}");
            return 1;
    }
}

var estate = new EstateGenerator(new GeneratorOptions(Seed: seed)).Generate();
Directory.CreateDirectory(outDir);

var files = new Dictionary<string, string>
{
    ["camera_ops.sqlserver.sql"] = Writers.CameraOpsSqlServer(estate),
    ["camera_ops_day2.sqlserver.sql"] = Writers.CameraOpsDay2SqlServer(estate),
    ["access_control.postgres.sql"] = Writers.AccessControlPostgres(estate),
    ["hr_export.csv"] = Writers.HrExportCsv(estate, day2: false),
    ["hr_export_day2.csv"] = Writers.HrExportCsv(estate, day2: true),
    ["ground_truth_identities.csv"] = Writers.GroundTruthIdentities(estate),
    ["ground_truth_links.csv"] = Writers.GroundTruthLinks(estate),
    ["ground_truth_day2_changes.csv"] = Writers.GroundTruthDay2Changes(estate),
};

foreach (var (name, content) in files)
{
    var path = Path.Combine(outDir, name);
    await File.WriteAllTextAsync(path, content.ReplaceLineEndings("\n"));
    Console.WriteLine($"wrote {path}");
}

Console.WriteLine(
    $"{estate.People.Count} people, {estate.Cameras.Count} camera rows, {estate.Grants.Count} grants (seed {seed}).");
return 0;

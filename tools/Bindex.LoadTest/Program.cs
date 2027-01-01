using System.Diagnostics;
using System.Globalization;
using Bindex.Core.Mapping;
using Bindex.Core.Resolution;
using Bindex.Data;
using Bindex.Data.Sync;
using Bindex.DemoEstate;
using Bindex.LoadTest;
using Microsoft.EntityFrameworkCore;

// Measures the pipeline at scale:
//   dotnet run -c Release --project tools/Bindex.LoadTest -- --cameras 1000000 --people 20000 [--db "<connection string>"]
// Without --db it measures mapping and resolution only; with --db it also applies the snapshot (twice:
// a first load, then an unchanged re-sync) to a fresh database it creates and drops.
//   dotnet run -c Release --project tools/Bindex.LoadTest -- --graph-bench "<connection string>"
// times the graph queries against a database filled by graph-bench.sql.
if (ArgText("--graph-bench") is { } graphDb)
{
    await GraphBench.RunAsync(graphDb);
    return 0;
}

var cameras = Arg("--cameras", 100_000);
var people = Arg("--people", 5_000);
var db = ArgText("--db");

Console.WriteLine($"Bindex load test: {cameras:N0} camera rows, {people:N0} people{(db is null ? string.Empty : ", applying to PostgreSQL")}");
var total = Stopwatch.StartNew();

var cameraMapping = Load("camera_ops.yaml");
var hrMapping = Load("hr_export.yaml");

var (mappedCameras, mapCamerasTime) = await Time(() => MappingEngine.ApplyAllAsync(cameraMapping, DemoRows.AsAsync(SyntheticRows.Cameras(cameras, people))));
var (mappedPeople, mapPeopleTime) = await Time(() => MappingEngine.ApplyAllAsync(hrMapping, DemoRows.AsAsync(SyntheticRows.People(people))));
Report("map cameras", cameras, mapCamerasTime);
Report("map people", people, mapPeopleTime);

var policy = new SurvivorshipPolicy { SourcePriority = ["hr_export", "camera_ops"] };
var (snapshot, resolveTime) = await Time(() => Task.FromResult(SnapshotResolver.Resolve([mappedPeople, mappedCameras], policy)));
Report("resolve", cameras + people, resolveTime);
Console.WriteLine($"  -> {snapshot.Identities.Entities.Count:N0} entities, {snapshot.Links.Relationships.Count:N0} relationships, " +
    $"{snapshot.Identities.Conflicts.Count:N0} conflicts, {snapshot.Links.Review.Count:N0} for review");

if (db is not null)
{
    await using var scratch = await ScratchDatabase.CreateAsync(db);
    await using (var context = scratch.CreateContext())
    {
        await context.Database.MigrateAsync();
    }

    var first = await ApplyAsync(scratch, snapshot, new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));
    Report("apply (first load)", snapshot.Identities.Entities.Count + snapshot.Links.Relationships.Count, first);
    var second = await ApplyAsync(scratch, snapshot, new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero));
    Report("apply (unchanged)", snapshot.Identities.Entities.Count + snapshot.Links.Relationships.Count, second);
}

Console.WriteLine($"total {total.Elapsed.TotalSeconds:F1} s, peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024):N0} MB");
return 0;

static async Task<TimeSpan> ApplyAsync(ScratchDatabase scratch, ResolvedSnapshot snapshot, DateTimeOffset at)
{
    await using var context = scratch.CreateContext();
    var watch = Stopwatch.StartNew();
    await new SnapshotApplier(context, new AuditLog(context)).ApplyAsync(snapshot.Identities, snapshot.Links, at);
    return watch.Elapsed;
}

static async Task<(T Result, TimeSpan Elapsed)> Time<T>(Func<Task<T>> work)
{
    var watch = Stopwatch.StartNew();
    var result = await work();
    return (result, watch.Elapsed);
}

static void Report(string stage, long items, TimeSpan elapsed) =>
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"  {stage,-20} {elapsed.TotalSeconds,8:F2} s   {items / Math.Max(elapsed.TotalSeconds, 0.001),12:N0} items/s"));

static CompiledMapping Load(string name) =>
    MappingLoader.Load(DemoRows.MappingYaml(name)).Mapping ?? throw new InvalidOperationException($"Mapping {name} is invalid.");

int Arg(string name, int fallback)
{
    var text = ArgText(name);
    return text is null ? fallback : int.Parse(text, CultureInfo.InvariantCulture);
}

string? ArgText(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

using System.Diagnostics;
using System.Globalization;
using Bindex.Core.Model;
using Bindex.Data;
using Bindex.Data.Queries;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bindex.LoadTest;

/// <summary>
/// Times the graph queries the web app uses (focal neighbourhood and search) against a large graph built by
/// <c>graph-bench.sql</c>. Uses the product's own <see cref="GraphQueries"/>, not hand-written SQL.
/// </summary>
internal static class GraphBench
{
    private const int Samples = 40;

    public static async Task RunAsync(string connectionString)
    {
        var options = ((DbContextOptionsBuilder<BindexDbContext>)new DbContextOptionsBuilder<BindexDbContext>()
            .UseBindexPostgres(new NpgsqlConnectionStringBuilder(connectionString) { CommandTimeout = 0 }.ConnectionString)).Options;
        await using var db = new BindexDbContext(options);
        var queries = new GraphQueries(db);

        var entities = await db.Entities.CountAsync();
        var edges = await db.Edges.CountAsync();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Graph: {entities:N0} entities, {edges:N0} edges"));
        Console.WriteLine();
        Console.WriteLine("| Query | Focal entities | p50 ms | p95 ms | max ms | nodes (median) |");
        Console.WriteLine("| --- | --- | --- | --- | --- | --- |");

        foreach (var (label, type) in new[]
        {
            ("user", EntityType.User), ("device", EntityType.Device), ("application (hub)", EntityType.Application),
            ("group (hub)", EntityType.Group), ("site (hub)", EntityType.Resource),
        })
        {
            var ids = await db.Entities.AsNoTracking().Where(e => e.Type == type)
                .OrderBy(e => e.Id).Take(Samples).Select(e => e.Id).ToListAsync();
            foreach (var depth in new[] { 1, 2 })
            {
                var times = new List<double>();
                var sizes = new List<int>();
                foreach (var id in ids)
                {
                    db.ChangeTracker.Clear();
                    var watch = Stopwatch.StartNew();
                    var n = await queries.GetNeighbourhoodAsync(id, depth, 200);
                    times.Add(watch.Elapsed.TotalMilliseconds);
                    sizes.Add(n.Nodes.Count);
                }

                Row($"neighbourhood, depth {depth}, {label}", ids.Count, times, Median(sizes));
            }
        }

        // One very large hub (a site with 300,000 devices), the worst case for a focal view.
        var mega = await db.Entities.AsNoTracking().Where(e => e.CanonicalKey == "site:MEGA").Select(e => (Guid?)e.Id).SingleOrDefaultAsync();
        if (mega is { } megaId)
        {
            foreach (var depth in new[] { 1, 2 })
            {
                var times = new List<double>();
                var size = 0;
                for (var i = 0; i < 5; i++)
                {
                    db.ChangeTracker.Clear();
                    var watch = Stopwatch.StartNew();
                    size = (await queries.GetNeighbourhoodAsync(megaId, depth, 200)).Nodes.Count;
                    times.Add(watch.Elapsed.TotalMilliseconds);
                }

                Row($"neighbourhood, depth {depth}, site with 300,000 devices", 1, times, size);
            }
        }

        foreach (var term in new[] { "smith", "Hannah Patel", "CAM-00123", "Group 42", "user1234@", "no-such-thing" })
        {
            var times = new List<double>();
            var found = 0;
            for (var i = 0; i < 5; i++)
            {
                var watch = Stopwatch.StartNew();
                found = (await queries.SearchAsync(term, null, 50)).Count;
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            Row($"search \"{term}\"", 5, times, found);
        }
    }

    private static void Row(string label, int count, List<double> times, int nodes)
    {
        times.Sort();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {label} | {count} | {Percentile(times, 0.5):F0} | {Percentile(times, 0.95):F0} | {times[^1]:F0} | {nodes} |"));
    }

    private static double Percentile(List<double> sorted, double p) => sorted[(int)Math.Min(sorted.Count - 1, Math.Floor(p * sorted.Count))];

    private static int Median(List<int> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}

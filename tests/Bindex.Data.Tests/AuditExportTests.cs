using System.Text;
using Bindex.Data.Export;
using Bindex.Data.Sync;

namespace Bindex.Data.Tests;

public class AuditExportTests
{
    [PostgresFact]
    public async Task NdjsonExportVerifiesOfflineAndDetectsTampering()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await ApplyDemoAsync(db);
        var exporter = new AuditExporter(db, new AuditLog(db));

        using var buffer = new MemoryStream();
        var written = await exporter.WriteAsync(buffer, AuditExportFormat.Ndjson, null, null);
        var records = await ReadAsync(buffer);

        Assert.Equal(written, records.Count);
        Assert.True(written > 700);
        var check = AuditExporter.VerifySlice(records);
        Assert.True(check.IsValid);
        Assert.Equal(Convert.ToHexStringLower(AuditLog.GenesisHash), check.AnchorHash);

        // Change one event's content: verification points at exactly that event.
        var victim = records[records.Count / 2];
        records[records.Count / 2] = victim with { After = "{\"tampered\":true}" };
        var tampered = AuditExporter.VerifySlice(records);
        Assert.False(tampered.IsValid);
        Assert.Equal(victim.Id, tampered.FirstBrokenEventId);

        // Remove an event: the next one no longer chains.
        var withGap = records.Where(r => r.Id != victim.Id + 10).Select(r => r.Id == victim.Id ? victim : r).ToList();
        Assert.Equal(victim.Id + 11, AuditExporter.VerifySlice(withGap).FirstBrokenEventId);
    }

    [PostgresFact]
    public async Task SliceFromTheMiddleIsAnchoredAndCsvHasOneRowPerEvent()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await ApplyDemoAsync(db);
        var exporter = new AuditExporter(db, new AuditLog(db));

        var all = await exporter.ReadAsync(null, null).ToListAsync();
        var tail = all.Skip(100).ToList();
        var check = AuditExporter.VerifySlice(tail);
        Assert.True(check.IsValid);
        Assert.Equal(all[99].Hash, check.AnchorHash);

        using var buffer = new MemoryStream();
        var written = await exporter.WriteAsync(buffer, AuditExportFormat.Csv, null, null);
        var lines = Encoding.UTF8.GetString(buffer.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("id,occurred_at,observed_at,channel,event_type", lines[0], StringComparison.Ordinal);
        Assert.Equal(all.Count, written);

        // JSON content contains commas, so every row must still parse to 13 fields.
        Assert.All(lines.Skip(1), line => Assert.Equal(13, CountCsvFields(line)));
    }

    [PostgresFact]
    public async Task RangeReportCountsAndVerifies()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await ApplyDemoAsync(db);
        var exporter = new AuditExporter(db, new AuditLog(db));
        var now = DateTimeOffset.UtcNow;

        var report = await exporter.ReportAsync(null, null, now);
        Assert.True(report.Range.IsValid);
        Assert.True(report.FullChain.IsValid);
        Assert.Equal(report.EventCount, report.ByEventType.Values.Sum());
        Assert.Equal(report.EventCount, report.ByChannel["Observed"]);
        Assert.Equal(57, report.ByEventType["grant_added"]);

        var empty = await exporter.ReportAsync(now.AddDays(1), now.AddDays(2), now);
        Assert.Equal(0, empty.EventCount);
        Assert.Null(empty.FirstEventId);
        Assert.True(empty.Range.IsValid);
    }

    private static async Task ApplyDemoAsync(BindexDbContext db)
    {
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);
        await new SnapshotApplier(db, new AuditLog(db)).ApplyAsync(identities, links, DemoSnapshots.Day1);
    }

    private static async Task<List<AuditExportRecord>> ReadAsync(MemoryStream buffer)
    {
        buffer.Position = 0;
        using var reader = new StreamReader(buffer, leaveOpen: true);
        return await AuditExporter.ReadNdjsonAsync(reader).ToListAsync();
    }

    private static int CountCsvFields(string line)
    {
        var fields = 1;
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                fields++;
            }
        }

        return fields;
    }
}

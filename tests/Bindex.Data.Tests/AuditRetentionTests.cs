using System.IO.Compression;
using Bindex.Core.Model;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bindex.Data.Tests;

public sealed class AuditRetentionTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "bindex-retention-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_archive))
        {
            Directory.Delete(_archive, recursive: true);
        }
    }

    [PostgresFact]
    public async Task DoesNothingUntilConfigured()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AppendAsync(db, 3, Now.AddDays(-400));

        var result = await Retention(db, days: null).RunAsync(Now);

        Assert.False(result.Ran);
        Assert.Equal(3, await db.AuditEvents.CountAsync());
    }

    [PostgresFact]
    public async Task ArchivesOldEventsAndTheChainStillVerifies()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AppendAsync(db, 10, Now.AddDays(-100));
        await AppendAsync(db, 5, Now.AddDays(-1));

        var result = await Retention(db, days: 30).RunAsync(Now);

        Assert.True(result.Ran);
        var checkpoint = Assert.IsType<Store.AuditCheckpoint>(result.Checkpoint);
        Assert.Equal(10, checkpoint.EventCount);
        Assert.Equal(5, await db.AuditEvents.CountAsync());
        Assert.Equal(1, await db.AuditCheckpoints.CountAsync());

        var chain = await new AuditLog(db).VerifyAsync();
        Assert.True(chain.IsValid);
        Assert.Equal(5, chain.EventsChecked);
        Assert.Equal(checkpoint.LastEventId, chain.AnchorEventId);

        // The archive verifies on its own, from the genesis hash to the checkpoint hash.
        var path = Path.Combine(_archive, checkpoint.ArchiveFile);
        var archived = await AuditRetention.VerifyArchiveAsync(path, checkpoint, AuditLog.GenesisHash);
        Assert.True(archived.IsValid);
        Assert.Equal(10, archived.RecordsChecked);

        // New events keep chaining after the cut, and a second run archives only what has aged since.
        await AppendAsync(db, 2, Now);
        Assert.True((await new AuditLog(db).VerifyAsync()).IsValid);
        var again = await Retention(db, days: 30).RunAsync(Now);
        Assert.False(again.Ran);
    }

    [PostgresFact]
    public async Task SecondCheckpointChainsFromTheFirst()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AppendAsync(db, 4, Now.AddDays(-200));
        await AppendAsync(db, 4, Now.AddDays(-50));
        await AppendAsync(db, 2, Now);

        var first = (await Retention(db, days: 100).RunAsync(Now)).Checkpoint!;
        var second = (await Retention(db, days: 30).RunAsync(Now)).Checkpoint!;

        Assert.Equal(first.LastEventId + 1, second.FirstEventId);
        var archived = await AuditRetention.VerifyArchiveAsync(Path.Combine(_archive, second.ArchiveFile), second, first.LastEventHash);
        Assert.True(archived.IsValid);
        Assert.True((await new AuditLog(db).VerifyAsync()).IsValid);
    }

    [PostgresFact]
    public async Task KeepsTheNewestEventSoTheChainNeverEmpties()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AppendAsync(db, 3, Now.AddDays(-90));

        var result = await Retention(db, days: 30).RunAsync(Now);

        Assert.Equal(2, result.Checkpoint!.EventCount);
        Assert.Equal(1, await db.AuditEvents.CountAsync());
        Assert.True((await new AuditLog(db).VerifyAsync()).IsValid);
    }

    [PostgresFact]
    public async Task TamperingIsDetectedInTheArchiveAndInWhatRemains()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AppendAsync(db, 6, Now.AddDays(-60));
        await AppendAsync(db, 3, Now);
        var checkpoint = (await Retention(db, days: 30).RunAsync(Now)).Checkpoint!;
        var path = Path.Combine(_archive, checkpoint.ArchiveFile);

        // Rewrite the archive with one event's actor changed: the file hash no longer matches.
        string text;
        await using (var read = new GZipStream(File.OpenRead(path), CompressionMode.Decompress))
        using (var reader = new StreamReader(read))
        {
            text = await reader.ReadToEndAsync();
        }

        Assert.Contains("\"actor\":\"tester\"", text, StringComparison.Ordinal);
        await using (var write = new GZipStream(File.Create(path), CompressionLevel.Optimal))
        await using (var writer = new StreamWriter(write))
        {
            await writer.WriteAsync(text.Replace("\"actor\":\"tester\"", "\"actor\":\"intruder\"", StringComparison.Ordinal));
        }

        Assert.False((await AuditRetention.VerifyArchiveAsync(path, checkpoint, AuditLog.GenesisHash)).IsValid);

        // Changing a remaining event breaks the live chain after the anchor.
        await db.Database.ExecuteSqlRawAsync("UPDATE audit_events SET actor = 'intruder' WHERE id = (SELECT min(id) FROM audit_events)");
        var chain = await new AuditLog(db).VerifyAsync();
        Assert.False(chain.IsValid);
    }

    private AuditRetention Retention(BindexDbContext db, int? days) =>
        new(db, Options.Create(new AuditRetentionOptions { RetentionDays = days, ArchiveDirectory = _archive }));

    private static async Task AppendAsync(BindexDbContext db, int count, DateTimeOffset observedAt)
    {
        var drafts = Enumerable.Range(0, count)
            .Select(_ => new AuditEventDraft("entity_added", SubjectKind.Entity, Guid.NewGuid(), null, "{\"n\":1}", observedAt, Actor: "tester"))
            .ToList();
        await new AuditLog(db).AppendAsync(drafts, observedAt);
    }
}

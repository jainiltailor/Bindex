using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bindex.Data.Export;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bindex.Data.Sync;

/// <summary>Settings for audit retention (section <c>Bindex:AuditRetention</c>).</summary>
public sealed class AuditRetentionOptions
{
    public const string SectionName = "Bindex:AuditRetention";

    /// <summary>Keep this many days of events in the database. Null (the default) keeps everything.</summary>
    public int? RetentionDays { get; set; }

    /// <summary>Where archived events are written, one gzip-compressed NDJSON file per run.</summary>
    public string ArchiveDirectory { get; set; } = "audit-archive";

    /// <summary>Events deleted per statement once archived.</summary>
    public int DeleteBatchSize { get; set; } = 5_000;
}

/// <summary>The outcome of one retention run.</summary>
public sealed record AuditRetentionResult(bool Ran, string Reason, AuditCheckpoint? Checkpoint);

/// <summary>
/// Moves old audit events out of the database without breaking the chain. Each run archives the oldest events
/// (by observed time) to a compressed NDJSON file, checks the archived slice, records a checkpoint holding the
/// last archived hash, and only then deletes the events. Verification of what remains starts from that hash,
/// and the archive file can be verified on its own at any time.
/// </summary>
public sealed class AuditRetention(BindexDbContext db, IOptions<AuditRetentionOptions> options)
{
    private const long AppendLockId = 7_426_001;

    public async Task<AuditRetentionResult> RunAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var settings = options.Value;
        if (settings.RetentionDays is not { } days || days < 1)
        {
            return new AuditRetentionResult(false, "Retention is not configured; every event is kept.", null);
        }

        var cutoff = now.AddDays(-days);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // The same lock as appends: nothing can be added to the chain while its tail is being cut.
        await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_xact_lock({AppendLockId})", ct);

        var last = await db.AuditEvents.AsNoTracking()
            .Where(e => e.ObservedAt < cutoff)
            .MaxAsync(e => (long?)e.Id, ct);
        if (last is null)
        {
            return new AuditRetentionResult(false, $"No events observed before {cutoff:O}.", null);
        }

        // Never leave the chain empty: the newest event always stays, so new appends keep chaining from it.
        var newest = await db.AuditEvents.MaxAsync(e => e.Id, ct);
        var lastId = Math.Min(last.Value, newest - 1);
        var anchor = await db.AuditCheckpoints.AsNoTracking().OrderByDescending(c => c.LastEventId).FirstOrDefaultAsync(ct);
        var firstId = await db.AuditEvents.Where(e => e.Id <= lastId).MinAsync(e => (long?)e.Id, ct);
        if (firstId is null)
        {
            return new AuditRetentionResult(false, "Only the newest event is old enough; it is kept to anchor the chain.", null);
        }

        Directory.CreateDirectory(settings.ArchiveDirectory);
        var fileName = $"audit-{firstId:D12}-{lastId:D12}.ndjson.gz";
        var path = Path.Combine(settings.ArchiveDirectory, fileName);

        var records = new List<AuditExportRecord>();
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
        await using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
        await using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)) { NewLine = "\n" })
        {
            var query = db.AuditEvents.AsNoTracking().Where(e => e.Id <= lastId).OrderBy(e => e.Id);
            await foreach (var audit in query.AsAsyncEnumerable().WithCancellation(ct))
            {
                var record = AuditExportRecord.Of(audit);
                records.Add(record);
                await writer.WriteLineAsync(JsonSerializer.Serialize(record, AuditExporter.JsonOptions));
            }
        }

        // The slice must chain from the previous checkpoint (or the genesis hash) before anything is deleted.
        var expectedAnchor = Convert.ToHexStringLower(anchor?.LastEventHash ?? AuditLog.GenesisHash);
        var slice = AuditExporter.VerifySlice(records);
        if (!slice.IsValid || !string.Equals(slice.AnchorHash, expectedAnchor, StringComparison.Ordinal))
        {
            File.Delete(path);
            throw new InvalidOperationException(
                $"Audit chain check failed at event {slice.FirstBrokenEventId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "anchor"}; nothing was archived or deleted.");
        }

        var checkpoint = new AuditCheckpoint
        {
            CreatedAt = now,
            FirstEventId = firstId.Value,
            LastEventId = lastId,
            EventCount = records.Count,
            LastEventHash = Convert.FromHexString(slice.LastHash!),
            ArchivedBefore = cutoff,
            ArchiveFile = fileName,
            ArchiveSha256 = await Sha256Async(path, ct),
        };
        db.AuditCheckpoints.Add(checkpoint);
        await db.SaveChangesAsync(ct);

        var batch = Math.Max(100, settings.DeleteBatchSize);
        for (var from = firstId.Value; from <= lastId; from += batch)
        {
            var to = Math.Min(lastId, from + batch - 1);
            await db.AuditEvents.Where(e => e.Id >= from && e.Id <= to).ExecuteDeleteAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new AuditRetentionResult(true, $"Archived {records.Count} event(s) to {fileName}.", checkpoint);
    }

    /// <summary>
    /// Checks an archive file on its own: its SHA-256 must match the checkpoint, its events must chain from
    /// <paramref name="expectedAnchorHash"/>, and its last hash must equal the checkpoint's.
    /// </summary>
    public static async Task<SliceVerification> VerifyArchiveAsync(
        string path, AuditCheckpoint checkpoint, byte[] expectedAnchorHash, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(expectedAnchorHash);
        if (!string.Equals(await Sha256Async(path, ct), checkpoint.ArchiveSha256, StringComparison.Ordinal))
        {
            return new SliceVerification(false, 0, checkpoint.FirstEventId, null, null);
        }

        await using var file = File.OpenRead(path);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        var records = new List<AuditExportRecord>();
        await foreach (var record in AuditExporter.ReadNdjsonAsync(reader, ct))
        {
            records.Add(record);
        }

        var slice = AuditExporter.VerifySlice(records);
        var anchored = string.Equals(slice.AnchorHash, Convert.ToHexStringLower(expectedAnchorHash), StringComparison.Ordinal);
        var ends = string.Equals(slice.LastHash, Convert.ToHexStringLower(checkpoint.LastEventHash), StringComparison.Ordinal);
        return slice.IsValid && anchored && ends ? slice : slice with { IsValid = false };
    }

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }
}

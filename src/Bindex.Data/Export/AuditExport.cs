using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bindex.Core.Model;
using Bindex.Data.Store;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Export;

/// <summary>File formats the audit log can be exported in.</summary>
public enum AuditExportFormat
{
    /// <summary>Comma-separated values with a header row, for spreadsheets.</summary>
    Csv = 1,

    /// <summary>One JSON object per line, for tools and offline verification.</summary>
    Ndjson = 2,
}

/// <summary>
/// One exported audit event. It carries both hashes, so an exported slice can be checked offline without
/// access to the database: the first record's <see cref="PreviousHash"/> anchors the slice to the chain.
/// </summary>
public sealed record AuditExportRecord(
    long Id,
    DateTimeOffset OccurredAt,
    DateTimeOffset ObservedAt,
    AuditChannel Channel,
    string EventType,
    SubjectKind SubjectKind,
    Guid SubjectId,
    string? Before,
    string? After,
    Guid? SourceId,
    string? Actor,
    string PreviousHash,
    string Hash)
{
    public static AuditExportRecord Of(AuditEvent audit)
    {
        ArgumentNullException.ThrowIfNull(audit);
        return new AuditExportRecord(
            audit.Id, audit.OccurredAt, audit.ObservedAt, audit.Channel, audit.EventType, audit.SubjectKind, audit.SubjectId,
            audit.Before, audit.After, audit.SourceId, audit.Actor,
            Convert.ToHexStringLower(audit.PreviousHash), Convert.ToHexStringLower(audit.Hash));
    }

    public AuditEvent ToEvent() => new()
    {
        Id = Id,
        OccurredAt = OccurredAt,
        ObservedAt = ObservedAt,
        Channel = Channel,
        EventType = EventType,
        SubjectKind = SubjectKind,
        SubjectId = SubjectId,
        Before = Before,
        After = After,
        SourceId = SourceId,
        Actor = Actor,
        PreviousHash = Convert.FromHexString(PreviousHash),
        Hash = Convert.FromHexString(Hash),
    };
}

/// <summary>The outcome of checking an exported slice of the audit log on its own.</summary>
public sealed record SliceVerification(bool IsValid, long RecordsChecked, long? FirstBrokenEventId, string? AnchorHash, string? LastHash);

/// <summary>A summary an auditor can file alongside an export: what is in the range, and whether the chain holds.</summary>
public sealed record AuditRangeReport(
    DateTimeOffset GeneratedAt,
    DateTimeOffset? From,
    DateTimeOffset? To,
    long EventCount,
    long? FirstEventId,
    long? LastEventId,
    IReadOnlyDictionary<string, long> ByEventType,
    IReadOnlyDictionary<string, long> ByChannel,
    SliceVerification Range,
    ChainVerification FullChain);

/// <summary>
/// Exports the audit log as CSV or NDJSON, and produces range reports. Ranges are by <c>observed_at</c>
/// (when Bindex recorded the event): <paramref name="from"/> inclusive, <paramref name="to"/> exclusive.
/// </summary>
public sealed class AuditExporter(BindexDbContext db, AuditLog log)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly string[] CsvHeader =
    [
        "id", "occurred_at", "observed_at", "channel", "event_type", "subject_kind", "subject_id",
        "before", "after", "source_id", "actor", "previous_hash", "hash",
    ];

    /// <summary>Events in the range, oldest first, streamed from the database.</summary>
    public async IAsyncEnumerable<AuditExportRecord> ReadAsync(
        DateTimeOffset? from, DateTimeOffset? to, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var query = db.AuditEvents.AsNoTracking()
            .Where(e => from == null || e.ObservedAt >= from)
            .Where(e => to == null || e.ObservedAt < to)
            .OrderBy(e => e.Id);

        await foreach (var audit in query.AsAsyncEnumerable().WithCancellation(ct))
        {
            yield return AuditExportRecord.Of(audit);
        }
    }

    /// <summary>Writes the range to <paramref name="output"/> in the chosen format. Returns the number of events written.</summary>
    public async Task<long> WriteAsync(
        Stream output, AuditExportFormat format, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), bufferSize: 64 * 1024, leaveOpen: true) { NewLine = "\n" };

        if (format == AuditExportFormat.Csv)
        {
            await writer.WriteLineAsync(string.Join(',', CsvHeader));
        }

        long count = 0;
        await foreach (var record in ReadAsync(from, to, ct))
        {
            await writer.WriteLineAsync(format == AuditExportFormat.Csv ? ToCsv(record) : JsonSerializer.Serialize(record, JsonOptions));
            count++;
        }

        await writer.FlushAsync(ct);
        return count;
    }

    /// <summary>Counts, ids and both chain checks for the range.</summary>
    public async Task<AuditRangeReport> ReportAsync(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now, CancellationToken ct = default)
    {
        var byType = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var byChannel = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var records = new List<AuditExportRecord>();
        await foreach (var record in ReadAsync(from, to, ct))
        {
            records.Add(record);
            byType[record.EventType] = byType.GetValueOrDefault(record.EventType) + 1;
            var channel = record.Channel.ToString();
            byChannel[channel] = byChannel.GetValueOrDefault(channel) + 1;
        }

        return new AuditRangeReport(
            now, from, to, records.Count, records.FirstOrDefault()?.Id, records.LastOrDefault()?.Id,
            byType, byChannel, VerifySlice(records), await log.VerifyAsync(ct: ct));
    }

    /// <summary>
    /// Checks an exported slice without the database: every record's hash must match its content, and each record
    /// must point at the hash of the one before it. A slice starting at the first event must start from the genesis hash.
    /// </summary>
    public static SliceVerification VerifySlice(IEnumerable<AuditExportRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        string? anchor = null;
        string? previous = null;
        long count = 0;
        foreach (var record in records)
        {
            count++;
            anchor ??= record.PreviousHash;
            var chained = previous is null
                ? record.Id != 1 || record.PreviousHash == Convert.ToHexStringLower(AuditLog.GenesisHash)
                : string.Equals(record.PreviousHash, previous, StringComparison.Ordinal);
            var recomputed = Convert.ToHexStringLower(AuditLog.ComputeHash(record.ToEvent()));
            if (!chained || !string.Equals(recomputed, record.Hash, StringComparison.Ordinal))
            {
                return new SliceVerification(false, count, record.Id, anchor, previous);
            }

            previous = record.Hash;
        }

        return new SliceVerification(true, count, null, anchor, previous);
    }

    /// <summary>Reads an NDJSON export back into records.</summary>
    public static async IAsyncEnumerable<AuditExportRecord> ReadNdjsonAsync(
        TextReader reader, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var lineNumber = 0;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            yield return JsonSerializer.Deserialize<AuditExportRecord>(line, JsonOptions)
                ?? throw new FormatException($"Line {lineNumber} is not an audit record.");
        }
    }

    private static string ToCsv(AuditExportRecord r) => string.Join(',',
        r.Id.ToString(CultureInfo.InvariantCulture),
        r.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
        r.ObservedAt.ToString("O", CultureInfo.InvariantCulture),
        r.Channel.ToString(),
        Csv(r.EventType),
        r.SubjectKind.ToString(),
        r.SubjectId.ToString("D"),
        Csv(r.Before),
        Csv(r.After),
        r.SourceId?.ToString("D") ?? string.Empty,
        Csv(r.Actor),
        r.PreviousHash,
        r.Hash);

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var safe = value;

        // Cells that a spreadsheet would treat as a formula are prefixed so they stay text.
        if (safe[0] is '=' or '+' or '-' or '@')
        {
            safe = "'" + safe;
        }

        return safe.IndexOfAny([',', '"', '\n', '\r']) >= 0 || !ReferenceEquals(safe, value)
            ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : safe;
    }
}

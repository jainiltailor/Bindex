using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bindex.Core.Model;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Sync;

/// <summary>An audit event before it is chained and stored.</summary>
public sealed record AuditEventDraft(
    string EventType,
    SubjectKind SubjectKind,
    Guid SubjectId,
    string? Before,
    string? After,
    DateTimeOffset OccurredAt,
    AuditChannel Channel = AuditChannel.Observed,
    Guid? SourceId = null,
    string? Actor = null);

/// <summary>The outcome of checking the hash chain.</summary>
/// <remarks><see cref="AnchorEventId"/> is the last archived event when older events were moved out by retention.</remarks>
public sealed record ChainVerification(bool IsValid, long EventsChecked, long? FirstBrokenEventId, long? AnchorEventId = null);

/// <summary>
/// The append-only audit log. Each event's hash covers its own content and the previous event's hash,
/// so changing or deleting any stored event breaks every hash after it, and <see cref="VerifyAsync"/> finds it.
/// </summary>
public sealed class AuditLog(BindexDbContext db)
{
    /// <summary>Lock id that serialises appends so two writers can never fork the chain.</summary>
    private const long AppendLockId = 7_426_001;

    public static readonly byte[] GenesisHash = new byte[32];

    /// <summary>From this many events in one append they are written with PostgreSQL COPY; their ids are then not read back.</summary>
    public int BulkInsertThreshold { get; set; } = 5_000;

    /// <summary>Appends events in order. Call inside a transaction; the chain lock is held until it commits.</summary>
    public async Task<IReadOnlyList<AuditEvent>> AppendAsync(
        IReadOnlyList<AuditEventDraft> drafts, DateTimeOffset observedAt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        if (drafts.Count == 0)
        {
            return [];
        }

        if (db.Database.IsRelational())
        {
            await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_xact_lock({AppendLockId})", ct);
        }

        var previous = await db.AuditEvents.OrderByDescending(e => e.Id).Select(e => e.Hash).FirstOrDefaultAsync(ct) ?? GenesisHash;
        var events = new List<AuditEvent>(drafts.Count);
        foreach (var draft in drafts)
        {
            var audit = new AuditEvent
            {
                OccurredAt = Truncate(draft.OccurredAt),
                ObservedAt = Truncate(observedAt),
                Channel = draft.Channel,
                EventType = draft.EventType,
                SubjectKind = draft.SubjectKind,
                SubjectId = draft.SubjectId,
                Before = draft.Before,
                After = draft.After,
                SourceId = draft.SourceId,
                Actor = draft.Actor,
                PreviousHash = previous,
            };
            audit.Hash = ComputeHash(audit);
            previous = audit.Hash;
            events.Add(audit);
        }

        if (events.Count >= BulkInsertThreshold && db.Database.IsNpgsql())
        {
            await BulkInsert.CopyAsync(db, events, ct);
            return events;
        }

        db.AuditEvents.AddRange(events);
        await db.SaveChangesAsync(ct);
        return events;
    }

    /// <summary>Recomputes every hash in order and reports the first event that does not match.</summary>
    public async Task<ChainVerification> VerifyAsync(CancellationToken ct = default)
    {
        // After retention, the remaining chain starts from the hash of the last archived event.
        var anchor = await db.AuditCheckpoints.AsNoTracking().OrderByDescending(c => c.LastEventId).FirstOrDefaultAsync(ct);
        var previous = anchor?.LastEventHash ?? GenesisHash;
        var afterId = anchor?.LastEventId ?? 0;
        long checkedCount = 0;
        var query = db.AuditEvents.AsNoTracking().Where(e => e.Id > afterId).OrderBy(e => e.Id);
        await foreach (var audit in query.AsAsyncEnumerable().WithCancellation(ct))
        {
            checkedCount++;
            if (!audit.PreviousHash.AsSpan().SequenceEqual(previous) || !ComputeHash(audit).AsSpan().SequenceEqual(audit.Hash))
            {
                return new ChainVerification(false, checkedCount, audit.Id, anchor?.LastEventId);
            }

            previous = audit.Hash;
        }

        // Events at or below the checkpoint must be gone; one left behind would mean the cut was tampered with.
        if (anchor is not null && await db.AuditEvents.AnyAsync(e => e.Id <= anchor.LastEventId, ct))
        {
            return new ChainVerification(false, checkedCount, anchor.LastEventId, anchor.LastEventId);
        }

        return new ChainVerification(true, checkedCount, null, anchor?.LastEventId);
    }

    /// <summary>SHA-256 over the previous hash and a fixed text form of the event's content.</summary>
    public static byte[] ComputeHash(AuditEvent audit)
    {
        ArgumentNullException.ThrowIfNull(audit);
        var content = string.Join('\n',
            Micros(audit.OccurredAt),
            Micros(audit.ObservedAt),
            ((int)audit.Channel).ToString(CultureInfo.InvariantCulture),
            audit.EventType,
            ((int)audit.SubjectKind).ToString(CultureInfo.InvariantCulture),
            audit.SubjectId.ToString("D"),
            CanonicalJson.Canonicalize(audit.Before) ?? string.Empty,
            CanonicalJson.Canonicalize(audit.After) ?? string.Empty,
            audit.SourceId?.ToString("D") ?? string.Empty,
            audit.Actor ?? string.Empty);

        var bytes = new byte[audit.PreviousHash.Length + Encoding.UTF8.GetByteCount(content)];
        audit.PreviousHash.CopyTo(bytes, 0);
        Encoding.UTF8.GetBytes(content, 0, content.Length, bytes, audit.PreviousHash.Length);
        return SHA256.HashData(bytes);
    }

    // PostgreSQL stores microseconds; hashing at that precision keeps stored and recomputed hashes equal.
    private static string Micros(DateTimeOffset value) => (value.UtcTicks / 10).ToString(CultureInfo.InvariantCulture);

    private static DateTimeOffset Truncate(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);
}

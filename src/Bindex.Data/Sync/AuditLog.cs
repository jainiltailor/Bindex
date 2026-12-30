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

/// <summary>The newest event of the chain. Record it outside Bindex to detect later truncation or rewriting.</summary>
public sealed record ChainHead(long EventId, string Hash);

/// <summary>Why a chain check failed.</summary>
public static class ChainProblem
{
    /// <summary>An event's stored hash does not match its content.</summary>
    public const string HashMismatch = "hash_mismatch";

    /// <summary>An event does not point at the hash of the event before it (an event was removed or inserted).</summary>
    public const string LinkMismatch = "link_mismatch";

    /// <summary>Events remain at or below the latest retention checkpoint.</summary>
    public const string CheckpointOverlap = "checkpoint_overlap";

    /// <summary>The expected head event no longer exists (the newest events were removed).</summary>
    public const string HeadMissing = "head_missing";

    /// <summary>The expected head event exists but its hash differs (history was rewritten).</summary>
    public const string HeadMismatch = "head_mismatch";
}

/// <summary>The outcome of checking the hash chain.</summary>
/// <remarks>
/// <see cref="AnchorEventId"/> is the last archived event when older events were moved out by retention.
/// <see cref="Head"/> is the newest event checked; <see cref="Problem"/> is one of <see cref="ChainProblem"/>.
/// </remarks>
public sealed record ChainVerification(
    bool IsValid,
    long EventsChecked,
    long? FirstBrokenEventId,
    long? AnchorEventId = null,
    ChainHead? Head = null,
    string? Problem = null);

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
    /// <param name="expectedHead">
    /// A head recorded earlier (for example from a previous check). A hash chain alone cannot tell that its newest
    /// events were deleted; comparing with a head kept outside the database can.
    /// </param>
    public async Task<ChainVerification> VerifyAsync(ChainHead? expectedHead = null, CancellationToken ct = default)
    {
        // After retention, the remaining chain starts from the hash of the last archived event.
        var anchor = await db.AuditCheckpoints.AsNoTracking().OrderByDescending(c => c.LastEventId).FirstOrDefaultAsync(ct);
        var previous = anchor?.LastEventHash ?? GenesisHash;
        var afterId = anchor?.LastEventId ?? 0;
        long checkedCount = 0;
        ChainHead? head = null;
        var expectedSeen = false;
        var query = db.AuditEvents.AsNoTracking().Where(e => e.Id > afterId).OrderBy(e => e.Id);
        await foreach (var audit in query.AsAsyncEnumerable().WithCancellation(ct))
        {
            checkedCount++;
            if (!audit.PreviousHash.AsSpan().SequenceEqual(previous))
            {
                return new ChainVerification(false, checkedCount, audit.Id, anchor?.LastEventId, head, ChainProblem.LinkMismatch);
            }

            if (!ComputeHash(audit).AsSpan().SequenceEqual(audit.Hash))
            {
                return new ChainVerification(false, checkedCount, audit.Id, anchor?.LastEventId, head, ChainProblem.HashMismatch);
            }

            head = new ChainHead(audit.Id, Convert.ToHexStringLower(audit.Hash));
            if (expectedHead is not null && audit.Id == expectedHead.EventId)
            {
                expectedSeen = true;
                if (!string.Equals(head.Hash, expectedHead.Hash, StringComparison.OrdinalIgnoreCase))
                {
                    return new ChainVerification(false, checkedCount, audit.Id, anchor?.LastEventId, head, ChainProblem.HeadMismatch);
                }
            }

            previous = audit.Hash;
        }

        // Events at or below the checkpoint must be gone; one left behind would mean the cut was tampered with.
        if (anchor is not null && await db.AuditEvents.AnyAsync(e => e.Id <= anchor.LastEventId, ct))
        {
            return new ChainVerification(false, checkedCount, anchor.LastEventId, anchor.LastEventId, head, ChainProblem.CheckpointOverlap);
        }

        // An expected head older than the checkpoint was archived legitimately; anything newer must still be present.
        if (expectedHead is not null && !expectedSeen && expectedHead.EventId > afterId)
        {
            return new ChainVerification(false, checkedCount, expectedHead.EventId, anchor?.LastEventId, head, ChainProblem.HeadMissing);
        }

        return new ChainVerification(true, checkedCount, null, anchor?.LastEventId, head);
    }

    /// <summary>SHA-256 over the previous hash and an unambiguous encoding of the event's content.</summary>
    /// <remarks>
    /// Each field is written as its UTF-8 byte length, a colon and the value; a missing value is written as "~".
    /// Length prefixes make the encoding injective: no choice of field values, including values that contain
    /// separators or newlines, can produce the same bytes as a different set of values.
    /// </remarks>
    public static byte[] ComputeHash(AuditEvent audit)
    {
        ArgumentNullException.ThrowIfNull(audit);
        var content = new StringBuilder(256);
        Field(content, Micros(audit.OccurredAt));
        Field(content, Micros(audit.ObservedAt));
        Field(content, ((int)audit.Channel).ToString(CultureInfo.InvariantCulture));
        Field(content, audit.EventType);
        Field(content, ((int)audit.SubjectKind).ToString(CultureInfo.InvariantCulture));
        Field(content, audit.SubjectId.ToString("D"));
        Field(content, CanonicalJson.Canonicalize(audit.Before));
        Field(content, CanonicalJson.Canonicalize(audit.After));
        Field(content, audit.SourceId?.ToString("D"));
        Field(content, audit.Actor);

        var text = content.ToString();
        var bytes = new byte[audit.PreviousHash.Length + Encoding.UTF8.GetByteCount(text)];
        audit.PreviousHash.CopyTo(bytes, 0);
        Encoding.UTF8.GetBytes(text, 0, text.Length, bytes, audit.PreviousHash.Length);
        return SHA256.HashData(bytes);
    }

    private static void Field(StringBuilder content, string? value)
    {
        if (value is null)
        {
            content.Append('~');
            return;
        }

        content.Append(Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
    }

    // PostgreSQL stores microseconds; hashing at that precision keeps stored and recomputed hashes equal.
    private static string Micros(DateTimeOffset value) => (value.UtcTicks / 10).ToString(CultureInfo.InvariantCulture);

    private static DateTimeOffset Truncate(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);
}

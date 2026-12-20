using Bindex.Core.Model;

namespace Bindex.Data.Store;

/// <summary>
/// A connected customer data source: how to reach it, how to map it, and how it is doing.
/// Secrets are never stored here: <see cref="ConnectionRef"/> names a configuration key
/// (an environment variable or secret store entry) that holds the connection string.
/// </summary>
public sealed class SourceSystem
{
    /// <summary>Kind given to sources that appear in mapped data but were never registered (the demo, for example).</summary>
    public const string UnregisteredKind = "unregistered";

    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Kind { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Configuration key holding the connection string, for example "Sources:camera_ops".</summary>
    public string? ConnectionRef { get; set; }

    /// <summary>Non-secret settings as JSON, for example a CSV path and its key columns.</summary>
    public string Settings { get; set; } = "{}";

    /// <summary>The YAML mapping for this source.</summary>
    public string? MappingYaml { get; set; }

    public bool Enabled { get; set; } = true;
    public int ScheduleMinutes { get; set; } = 60;

    /// <summary>Hash of the columns the mapping reads; a change means the source schema drifted.</summary>
    public string? SchemaFingerprint { get; set; }

    /// <summary>Set when syncing is paused, with the reason (for example schema drift). Cleared by a person.</summary>
    public string? PausedReason { get; set; }

    public DateTimeOffset? LastSyncAt { get; set; }
    public string? LastStatus { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// The stable identity of one real-world thing (a user, a device, an application...).
/// Its attributes over time live in <see cref="EntityVersion"/> rows.
/// </summary>
public sealed class CanonicalEntity
{
    public Guid Id { get; set; }
    public EntityType Type { get; set; }

    /// <summary>The normalised strong key, for example a lower-case email or a 12-digit MAC.</summary>
    public required string CanonicalKey { get; set; }

    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }

    /// <summary>Consecutive syncs this entity was missing from. It is removed once this reaches the configured limit.</summary>
    public int MissedSyncs { get; set; }

    public List<EntityVersion> Versions { get; } = [];
}

/// <summary>An entity's attributes during one period. The current version has no <see cref="ValidTo"/>.</summary>
public sealed class EntityVersion
{
    public long Id { get; set; }
    public Guid EntityId { get; set; }
    public required string DisplayName { get; set; }
    public string? Status { get; set; }

    /// <summary>Customer-specific attributes as a JSON object.</summary>
    public string Attributes { get; set; } = "{}";

    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset? ValidTo { get; set; }
}

/// <summary>One extracted source row, kept so every canonical fact can be traced back to it.</summary>
public sealed class SourceRecord
{
    public Guid Id { get; set; }
    public Guid SourceId { get; set; }
    public required string SourceObject { get; set; }
    public required string SourceKey { get; set; }
    public Guid? EntityId { get; set; }

    /// <summary>The raw row as a JSON object.</summary>
    public string Payload { get; set; } = "{}";

    public required string RowHash { get; set; }
    public DateTimeOffset ExtractedAt { get; set; }
}

/// <summary>A relationship between two entities during one period, such as Device RUNS Application.</summary>
public sealed class Edge
{
    public Guid Id { get; set; }
    public required string Type { get; set; }
    public Guid FromEntityId { get; set; }
    public Guid ToEntityId { get; set; }
    public string Properties { get; set; } = "{}";
    public LinkDerivation Derivation { get; set; }
    public double Confidence { get; set; }
    public string? RuleId { get; set; }
    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset? ValidTo { get; set; }
}

/// <summary>
/// A permission during one period: a principal (user or group) holds a privilege on a resource,
/// optionally inherited through another group (<see cref="ViaEntityId"/>).
/// </summary>
public sealed class AccessGrant
{
    public Guid Id { get; set; }
    public Guid PrincipalId { get; set; }
    public required string Privilege { get; set; }
    public Guid ResourceId { get; set; }
    public string? Scope { get; set; }
    public Guid? ViaEntityId { get; set; }
    public LinkDerivation Derivation { get; set; }
    public double Confidence { get; set; }
    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset? ValidTo { get; set; }
}

/// <summary>Links an entity, edge or grant to a source record that supports it.</summary>
public sealed class Evidence
{
    public long Id { get; set; }
    public SubjectKind OwnerKind { get; set; }
    public Guid OwnerId { get; set; }
    public Guid SourceRecordId { get; set; }
}

/// <summary>One append-only audit event. Each event's hash covers the previous event's hash.</summary>
public sealed class AuditEvent
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
    public AuditChannel Channel { get; set; }
    public required string EventType { get; set; }
    public SubjectKind SubjectKind { get; set; }
    public Guid SubjectId { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
    public Guid? SourceId { get; set; }
    public string? Actor { get; set; }
    public byte[] PreviousHash { get; set; } = [];
    public byte[] Hash { get; set; } = [];
}

/// <summary>
/// One thing a policy rule flagged, kept across syncs: it stays open while the rule still matches the subject
/// and resolves itself when a later evaluation no longer finds it.
/// </summary>
public sealed class PolicyFinding
{
    public Guid Id { get; set; }
    public required string RuleId { get; set; }
    public Guid SubjectId { get; set; }
    public required string Severity { get; set; }
    public required string Message { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

/// <summary>
/// A point in the audit chain below which events were archived to a file and removed from the database.
/// Verification of the remaining chain starts from <see cref="LastEventHash"/>.
/// </summary>
public sealed class AuditCheckpoint
{
    public long Id { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public long FirstEventId { get; set; }
    public long LastEventId { get; set; }
    public long EventCount { get; set; }
    public byte[] LastEventHash { get; set; } = [];
    public DateTimeOffset ArchivedBefore { get; set; }
    public required string ArchiveFile { get; set; }
    public required string ArchiveSha256 { get; set; }
}

/// <summary>
/// Something a person should look at, kept across syncs: an identity conflict, a link that matched several
/// entities or none, or a row a mapping could not use. It resolves itself when a later sync no longer sees it.
/// </summary>
public sealed class ReviewRecord
{
    public Guid Id { get; set; }
    public required string Kind { get; set; }

    /// <summary>Hash of what the item is about, so the same problem is one item across syncs.</summary>
    public required string Fingerprint { get; set; }

    public required string Description { get; set; }
    public string? Source { get; set; }
    public string? SourceObject { get; set; }
    public string? RowKey { get; set; }

    /// <summary>open, dismissed (a person decided it is fine) or resolved (no longer seen).</summary>
    public string Status { get; set; } = ReviewStatus.Open;

    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
}

public static class ReviewStatus
{
    public const string Open = "open";
    public const string Dismissed = "dismissed";
    public const string Resolved = "resolved";
}

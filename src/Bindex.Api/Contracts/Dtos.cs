using System.Text.Json;
using Bindex.Core.Model;
using Bindex.Data.Queries;

namespace Bindex.Api.Contracts;

public sealed record EntityDto(
    Guid Id,
    EntityType Type,
    string Key,
    string DisplayName,
    string? Status,
    JsonElement Attributes,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidTo)
{
    public static EntityDto Of(EntitySnapshot s) =>
        new(s.Id, s.Type, s.CanonicalKey, s.DisplayName, s.Status, Json.Parse(s.Attributes) ?? default, s.ValidFrom, s.ValidTo);
}

public sealed record EdgeDto(
    Guid Id,
    string Type,
    Guid From,
    Guid To,
    LinkDerivation Derivation,
    double Confidence,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidTo)
{
    public static EdgeDto Of(EdgeSnapshot e) => new(e.Id, e.Type, e.FromEntityId, e.ToEntityId, e.Derivation, e.Confidence, e.ValidFrom, e.ValidTo);
}

public sealed record GraphDto(Guid Focal, IReadOnlyList<EntityDto> Nodes, IReadOnlyList<EdgeDto> Edges, bool Truncated);

public sealed record GrantDto(
    Guid Id,
    EntityDto? Principal,
    string Privilege,
    EntityDto? Resource,
    LinkDerivation Derivation,
    double Confidence,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidTo);

public sealed record AuditEntryDto(
    long Id,
    DateTimeOffset OccurredAt,
    DateTimeOffset ObservedAt,
    AuditChannel Channel,
    string EventType,
    SubjectKind SubjectKind,
    Guid SubjectId,
    JsonElement? Before,
    JsonElement? After,
    string? Actor)
{
    public static AuditEntryDto Of(AuditEntry e) =>
        new(e.Id, e.OccurredAt, e.ObservedAt, e.Channel, e.EventType, e.SubjectKind, e.SubjectId, Json.Parse(e.Before), Json.Parse(e.After), e.Actor);
}

internal static class Json
{
    public static JsonElement? Parse(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

/// <summary>A grant that reaches a principal; <see cref="Via"/> names the groups in between, nearest first.</summary>
public sealed record EffectiveGrantDto(GrantDto Grant, IReadOnlyList<EntityDto> Via, bool Wildcard);

public sealed record EffectiveAccessDto(
    EntityDto Principal,
    IReadOnlyList<EntityDto> Groups,
    IReadOnlyList<EffectiveGrantDto> Grants,
    bool Truncated);

/// <summary>An entity that can reach a resource through <see cref="Grant"/>.</summary>
public sealed record AccessHolderDto(EntityDto Entity, GrantDto Grant, IReadOnlyList<EntityDto> Via, bool Wildcard);

public sealed record SourceRowDto(Guid RecordId, string Source, string SourceKind, string SourceObject, string RowKey, DateTimeOffset ExtractedAt)
{
    public static SourceRowDto Of(SourceRowInfo r) => new(r.RecordId, r.Source, r.SourceKind, r.SourceObject, r.RowKey, r.ExtractedAt);
}

public sealed record LinkProvenanceDto(
    string Kind,
    Guid Id,
    LinkDerivation Derivation,
    double Confidence,
    string? RuleId,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidTo,
    IReadOnlyList<SourceRowDto> Evidence)
{
    public static LinkProvenanceDto Of(LinkProvenance p) =>
        new(p.Kind.ToString(), p.Id, p.Derivation, p.Confidence, p.RuleId, p.ValidFrom, p.ValidTo, [.. p.Evidence.Select(SourceRowDto.Of)]);
}

public sealed record AuditCheckpointDto(
    long Id,
    DateTimeOffset CreatedAt,
    long FirstEventId,
    long LastEventId,
    long EventCount,
    string LastEventHash,
    DateTimeOffset ArchivedBefore,
    string ArchiveFile,
    string ArchiveSha256)
{
    public static AuditCheckpointDto Of(Bindex.Data.Store.AuditCheckpoint c) =>
        new(c.Id, c.CreatedAt, c.FirstEventId, c.LastEventId, c.EventCount, Convert.ToHexStringLower(c.LastEventHash),
            c.ArchivedBefore, c.ArchiveFile, c.ArchiveSha256);
}

public sealed record AuditRetentionDto(bool Ran, string Reason, AuditCheckpointDto? Checkpoint);

public sealed record PolicyFindingDto(
    Guid Id,
    string RuleId,
    string Severity,
    string Message,
    EntityDto? Subject,
    Guid SubjectId,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset? ResolvedAt);

public sealed record PolicySummaryDto(string RuleId, string Severity, int Count);

public sealed record PolicyRunDto(DateTimeOffset At, int NewFindings, int StillOpen, int Resolved);

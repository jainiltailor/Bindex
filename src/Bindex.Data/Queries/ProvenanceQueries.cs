using Bindex.Core.Model;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Queries;

/// <summary>One source row behind an entity, edge or grant.</summary>
public sealed record SourceRowInfo(
    Guid RecordId,
    string Source,
    string SourceKind,
    string SourceObject,
    string RowKey,
    DateTimeOffset ExtractedAt);

/// <summary>Why a link exists: how it was derived, how sure Bindex is, and the source rows behind it.</summary>
public sealed record LinkProvenance(
    SubjectKind Kind,
    Guid Id,
    LinkDerivation Derivation,
    double Confidence,
    string? RuleId,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidTo,
    IReadOnlyList<SourceRowInfo> Evidence);

/// <summary>Answers "why is this here?" for entities, edges and grants.</summary>
public sealed class ProvenanceQueries(BindexDbContext db)
{
    /// <summary>Every source row that describes the entity.</summary>
    public Task<IReadOnlyList<SourceRowInfo>> GetEntitySourcesAsync(Guid entityId, CancellationToken ct = default) =>
        EvidenceAsync(SubjectKind.Entity, entityId, ct);

    public async Task<LinkProvenance?> GetEdgeAsync(Guid edgeId, CancellationToken ct = default)
    {
        var edge = await db.Edges.AsNoTracking().SingleOrDefaultAsync(e => e.Id == edgeId, ct);
        return edge is null
            ? null
            : new LinkProvenance(SubjectKind.Edge, edge.Id, edge.Derivation, edge.Confidence, edge.RuleId, edge.ValidFrom, edge.ValidTo,
                await EvidenceAsync(SubjectKind.Edge, edge.Id, ct));
    }

    public async Task<LinkProvenance?> GetGrantAsync(Guid grantId, CancellationToken ct = default)
    {
        var grant = await db.Grants.AsNoTracking().SingleOrDefaultAsync(g => g.Id == grantId, ct);
        return grant is null
            ? null
            : new LinkProvenance(SubjectKind.Grant, grant.Id, grant.Derivation, grant.Confidence, null, grant.ValidFrom, grant.ValidTo,
                await EvidenceAsync(SubjectKind.Grant, grant.Id, ct));
    }

    private async Task<IReadOnlyList<SourceRowInfo>> EvidenceAsync(SubjectKind kind, Guid ownerId, CancellationToken ct) =>
        await (from evidence in db.Evidence.AsNoTracking()
               join record in db.SourceRecords.AsNoTracking() on evidence.SourceRecordId equals record.Id
               join source in db.Sources.AsNoTracking() on record.SourceId equals source.Id
               where evidence.OwnerKind == kind && evidence.OwnerId == ownerId
               orderby source.Name, record.SourceObject, record.SourceKey
               select new SourceRowInfo(record.Id, source.Name, source.Kind, record.SourceObject, record.SourceKey, record.ExtractedAt))
            .ToListAsync(ct);
}

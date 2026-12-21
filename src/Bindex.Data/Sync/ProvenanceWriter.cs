using Bindex.Core.Mapping;
using Bindex.Core.Model;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Sync;

/// <summary>
/// Records where everything came from: one source record per source row, and evidence rows tying each entity,
/// edge and grant to the source rows behind it. This is what answers "why is this here?".
/// </summary>
/// <remarks>
/// One source row can describe several entities (a camera row yields a device, its model and its site), so
/// entities are tied to rows through evidence, like links. Only missing evidence is written, so a steady
/// estate costs no writes on later syncs.
/// </remarks>
internal sealed class ProvenanceWriter(BindexDbContext db)
{
    public async Task WriteAsync(
        IReadOnlyDictionary<(SubjectKind Kind, Guid Id), IReadOnlyList<SourceRowRef>> owners,
        DateTimeOffset at,
        CancellationToken ct,
        IReadOnlyList<SourceRowRef>? recordsOnly = null)
    {
        // Rows kept only so they are not read twice (activity events), with no owner to tie them to.
        recordsOnly ??= [];
        var allRows = owners.Values.SelectMany(r => r).Concat(recordsOnly).ToList();
        if (allRows.Count == 0)
        {
            return;
        }

        var sourceIds = await SourceIdsAsync(allRows.Select(r => r.Source).Distinct(StringComparer.Ordinal), at, ct);
        var ids = sourceIds.Values.ToArray();
        var records = await db.SourceRecords
            .Where(r => ids.Contains(r.SourceId))
            .ToDictionaryAsync(r => (r.SourceId, r.SourceObject, r.SourceKey), ct);

        var ownerIds = owners.Keys.Select(k => k.Id).Distinct().ToArray();
        var existing = (await db.Evidence.AsNoTracking()
                .Where(e => ownerIds.Contains(e.OwnerId))
                .Select(e => new { e.OwnerKind, e.OwnerId, e.SourceRecordId })
                .ToListAsync(ct))
            .Select(e => (e.OwnerKind, e.OwnerId, e.SourceRecordId))
            .ToHashSet();

        foreach (var row in recordsOnly)
        {
            Record(row);
        }

        foreach (var ((kind, ownerId), rows) in owners)
        {
            foreach (var row in rows)
            {
                var record = Record(row);
                if (existing.Add((kind, ownerId, record.Id)))
                {
                    db.Evidence.Add(new Evidence { OwnerKind = kind, OwnerId = ownerId, SourceRecordId = record.Id });
                }
            }
        }

        SourceRecord Record(SourceRowRef row)
        {
            var key = (sourceIds[row.Source], row.SourceObject.ToString(), row.RowKey);
            if (!records.TryGetValue(key, out var record))
            {
                record = new SourceRecord
                {
                    Id = Guid.CreateVersion7(at),
                    SourceId = key.Item1,
                    SourceObject = key.Item2,
                    SourceKey = key.Item3,
                    RowHash = string.Empty,
                    ExtractedAt = at,
                };
                db.SourceRecords.Add(record);
                records[key] = record;
            }

            return record;
        }
    }

    private async Task<Dictionary<string, Guid>> SourceIdsAsync(IEnumerable<string> names, DateTimeOffset at, CancellationToken ct)
    {
        var wanted = names.ToArray();
        var known = await db.Sources.Where(s => wanted.Contains(s.Name)).ToDictionaryAsync(s => s.Name, s => s.Id, StringComparer.Ordinal, ct);
        foreach (var name in wanted.Where(n => !known.ContainsKey(n)))
        {
            var source = new SourceSystem
            {
                Id = Guid.CreateVersion7(at),
                Name = name,
                Kind = SourceSystem.UnregisteredKind,
                CreatedAt = at,
                Enabled = false,
            };
            db.Sources.Add(source);
            known[name] = source.Id;
        }

        return known;
    }
}

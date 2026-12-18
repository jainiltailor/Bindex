using Bindex.Connectors;
using Bindex.Core.Discovery;
using Bindex.Data;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Pipeline;

/// <summary>The outcome of scanning every enabled source for hidden links.</summary>
public sealed record LinkDiscoveryResult(
    IReadOnlyList<LinkSuggestion> Suggestions,
    int ColumnsScanned,
    IReadOnlyList<string> SourcesScanned,
    IReadOnlyDictionary<string, string> Failures);

/// <summary>
/// Samples every enabled source (up to a row and object limit) and looks for columns whose values point at
/// a unique column elsewhere, within one source or across sources. Results are suggestions for a person
/// to confirm by adding a relationship to a mapping; nothing is linked automatically.
/// </summary>
public sealed class LinkDiscovery(BindexDbContext db, ConnectorFactory connectors)
{
    public async Task<LinkDiscoveryResult> RunAsync(
        int maxRowsPerObject = ColumnValueCollector.DefaultMaxRows,
        int maxObjectsPerSource = 25,
        InclusionDependencyFinder.Options? options = null,
        CancellationToken ct = default)
    {
        var sources = await db.Sources.AsNoTracking().Where(s => s.Enabled).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        var columns = new List<ColumnValues>();
        var scanned = new List<string>();
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var source in sources)
        {
            try
            {
                var connector = connectors.Create(source);
                var schema = await connector.DiscoverSchemaAsync(ct);
                foreach (var target in schema.Objects.Take(maxObjectsPerSource))
                {
                    var rows = connector.ExtractSnapshotAsync(target.Ref, new ExtractOptions(PageSize: Math.Min(maxRowsPerObject, 5_000)), ct);
                    columns.AddRange(await ColumnValueCollector.CollectAsync(source.Name, rows, maxRowsPerObject, ct));
                }

                scanned.Add(source.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures[source.Name] = ex.Message;
            }
        }

        return new LinkDiscoveryResult(InclusionDependencyFinder.Find(columns, options), columns.Count, scanned, failures);
    }
}

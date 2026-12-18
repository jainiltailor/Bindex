using Bindex.Connectors;

namespace Bindex.Core.Discovery;

/// <summary>Reads rows of one object and gathers each column's distinct normalised values, for link discovery.</summary>
public static class ColumnValueCollector
{
    public const int DefaultMaxRows = 10_000;

    public static async Task<IReadOnlyList<ColumnValues>> CollectAsync(
        string source, IAsyncEnumerable<SourceRow> rows, int maxRows = DefaultMaxRows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var values = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var nulls = new Dictionary<string, long>(StringComparer.Ordinal);
        string? objectName = null;
        long count = 0;

        await foreach (var row in rows.WithCancellation(ct))
        {
            if (count >= maxRows)
            {
                break;
            }

            count++;
            objectName ??= row.Source.ToString();
            foreach (var (column, raw) in row.Values)
            {
                if (!values.TryGetValue(column, out var set))
                {
                    values[column] = set = new HashSet<string>(StringComparer.Ordinal);
                    nulls[column] = 0;
                }

                if (InclusionDependencyFinder.Normalise(raw) is { } value)
                {
                    set.Add(value);
                }
                else
                {
                    nulls[column]++;
                }
            }
        }

        return [.. values.Select(kv => new ColumnValues(new ColumnRef(source, objectName ?? string.Empty, kv.Key), kv.Value, count, nulls[kv.Key]))];
    }
}

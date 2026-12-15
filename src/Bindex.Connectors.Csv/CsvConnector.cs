using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Bindex.Connectors.Csv;

/// <summary>Settings for one CSV file source.</summary>
/// <param name="FilePath">Path to the file. It is only ever opened for reading.</param>
/// <param name="KeyColumns">Columns that identify a row. When empty, the 1-based data row number is used.</param>
public sealed record CsvConnectorOptions(string FilePath, IReadOnlyList<string>? KeyColumns = null, char Delimiter = ',')
{
    public const string RowNumberColumn = "_row";
}

/// <summary>
/// Read-only connector for a CSV export with a header row. The file is one source object named after it.
/// Values are returned as text; types are inferred from a sample during discovery.
/// </summary>
public sealed class CsvConnector(CsvConnectorOptions settings) : IConnector
{
    private const int TypeSampleSize = 1000;

    public string Kind => "csv";

    public SourceObjectRef ObjectRef => new(null, Path.GetFileNameWithoutExtension(settings.FilePath));

    public async Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var header = await ReadHeaderAsync(cancellationToken);
            return new ConnectionTestResult(true, $"Read {Path.GetFileName(settings.FilePath)} with {header.Length} columns", stopwatch.Elapsed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return new ConnectionTestResult(false, ex.Message, stopwatch.Elapsed);
        }
    }

    public async Task<SourceSchema> DiscoverSchemaAsync(CancellationToken cancellationToken)
    {
        string[]? header = null;
        var samples = new List<string[]>();
        long rows = 0;

        await foreach (var record in ReadAllAsync(cancellationToken))
        {
            if (header is null)
            {
                header = record;
                continue;
            }

            rows++;
            if (samples.Count < TypeSampleSize)
            {
                samples.Add(record);
            }
        }

        header ??= [];
        var columns = header
            .Select((name, i) => new SourceColumn(
                name,
                CsvTypes.Infer(samples.Select(r => i < r.Length ? r[i] : string.Empty)),
                samples.Any(r => i >= r.Length || r[i].Length == 0),
                i + 1))
            .ToList();

        var keys = settings.KeyColumns is { Count: > 0 } k ? k.ToList() : [CsvConnectorOptions.RowNumberColumn];
        return new SourceSchema([new SourceObject(ObjectRef, columns, keys, [], rows)], DateTimeOffset.UtcNow);
    }

    public async IAsyncEnumerable<SourceRow> ExtractSnapshotAsync(
        SourceObjectRef source,
        ExtractOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source != ObjectRef)
        {
            throw new InvalidOperationException($"Source object {source} was not found; this CSV source is {ObjectRef}.");
        }

        string[]? header = null;
        long rowNumber = 0;
        await foreach (var record in ReadAllAsync(cancellationToken))
        {
            if (header is null)
            {
                header = record;
                foreach (var key in settings.KeyColumns ?? [])
                {
                    if (!header.Contains(key, StringComparer.Ordinal))
                    {
                        throw new InvalidOperationException($"Key column '{key}' is not in the CSV header.");
                    }
                }

                continue;
            }

            rowNumber++;
            var values = new Dictionary<string, object?>(header.Length, StringComparer.Ordinal);
            for (var i = 0; i < header.Length; i++)
            {
                values[header[i]] = i < record.Length && record[i].Length > 0 ? record[i] : null;
            }

            IReadOnlyDictionary<string, object?> keyValues = settings.KeyColumns is { Count: > 0 } keys
                ? keys.ToDictionary(k => k, k => values[k], StringComparer.Ordinal)
                : new Dictionary<string, object?> { [CsvConnectorOptions.RowNumberColumn] = rowNumber };

            yield return new SourceRow(source, keyValues, values);
        }
    }

    private async Task<string[]> ReadHeaderAsync(CancellationToken cancellationToken)
    {
        await foreach (var record in ReadAllAsync(cancellationToken))
        {
            return record;
        }

        throw new FormatException("The CSV file is empty.");
    }

    private async IAsyncEnumerable<string[]> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(settings.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        await foreach (var record in CsvReader.ReadRecordsAsync(reader, settings.Delimiter))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return record;
        }
    }
}

/// <summary>Infers a column type name from sample text values.</summary>
public static class CsvTypes
{
    public static string Infer(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var present = values.Where(v => v.Length > 0).ToList();
        if (present.Count == 0)
        {
            return "text";
        }

        if (present.All(v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
        {
            return "integer";
        }

        if (present.All(v => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out _)))
        {
            return "decimal";
        }

        if (present.All(v => DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
        {
            return "date";
        }

        if (present.All(v => bool.TryParse(v, out _)))
        {
            return "boolean";
        }

        return "text";
    }
}

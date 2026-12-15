using System.Globalization;
using System.Text.RegularExpressions;

namespace Bindex.Connectors.Profiling;

/// <summary>A value shape the profiler recognises. Used to suggest mappings (an email column is a user key).</summary>
public enum ValuePattern
{
    Email,
    MacAddress,
    IPv4,
    Uuid,
    WholeNumber,
    DecimalNumber,
    Date,
    SerialNumber,
    DirectoryLogin,
}

/// <summary>What the profiler learned about one column.</summary>
public sealed record ColumnProfile(
    string Column,
    long RowCount,
    long NullCount,
    long DistinctCount,
    IReadOnlyDictionary<ValuePattern, double> PatternShares,
    IReadOnlyList<string> Samples)
{
    /// <summary>Share of rows with no value (null or blank).</summary>
    public double NullRate => RowCount == 0 ? 0 : (double)NullCount / RowCount;

    /// <summary>Distinct non-null values divided by non-null values. 1.0 means every value is unique.</summary>
    public double DistinctRatio => RowCount - NullCount == 0 ? 0 : (double)DistinctCount / (RowCount - NullCount);

    /// <summary>The pattern that most non-null values match, if at least 90% match it.</summary>
    public ValuePattern? DominantPattern =>
        PatternShares.Where(p => p.Value >= 0.9).OrderByDescending(p => p.Value).ThenBy(p => p.Key)
            .Select(p => (ValuePattern?)p.Key).FirstOrDefault();

    /// <summary>True when every non-null value is distinct and nothing is null: a candidate key.</summary>
    public bool IsCandidateKey => RowCount > 0 && NullCount == 0 && DistinctCount == RowCount;
}

/// <summary>
/// Profiles columns from a stream of rows: null rate, distinctness and recognised value patterns.
/// Values are compared after trimming and ignoring letter case, as a human would read them.
/// </summary>
public static partial class ColumnProfiler
{
    public const int DefaultMaxRows = 10_000;
    private const int SampleCount = 5;

    public static async Task<IReadOnlyList<ColumnProfile>> ProfileAsync(
        IAsyncEnumerable<SourceRow> rows, int maxRows = DefaultMaxRows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var states = new Dictionary<string, ColumnState>(StringComparer.Ordinal);
        var order = new List<string>();
        long rowCount = 0;

        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            if (rowCount >= maxRows)
            {
                break;
            }

            rowCount++;
            foreach (var (column, value) in row.Values)
            {
                if (!states.TryGetValue(column, out var state))
                {
                    states[column] = state = new ColumnState();
                    order.Add(column);
                }

                state.Add(ToText(value));
            }
        }

        return order.Select(c => states[c].ToProfile(c, rowCount)).ToList();
    }

    /// <summary>Profiles in-memory values; handy for tests and previews.</summary>
    public static ColumnProfile ProfileValues(string column, IEnumerable<string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var state = new ColumnState();
        long count = 0;
        foreach (var value in values)
        {
            state.Add(value);
            count++;
        }

        return state.ToProfile(column, count);
    }

    /// <summary>Every pattern the value matches.</summary>
    public static IEnumerable<ValuePattern> Match(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var v = value.Trim();
        if (EmailRegex().IsMatch(v)) yield return ValuePattern.Email;
        if (MacRegex().IsMatch(v)) yield return ValuePattern.MacAddress;
        if (IsIPv4(v)) yield return ValuePattern.IPv4;
        if (System.Guid.TryParse(v, out _)) yield return ValuePattern.Uuid;
        if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) yield return ValuePattern.WholeNumber;
        if (decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out _)) yield return ValuePattern.DecimalNumber;
        if (DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || DateTime.TryParseExact(v, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            yield return ValuePattern.Date;
        }

        if (SerialRegex().IsMatch(v)) yield return ValuePattern.SerialNumber;
        if (LoginRegex().IsMatch(v)) yield return ValuePattern.DirectoryLogin;
    }

    private static bool IsIPv4(string value)
    {
        var parts = value.Split('.');
        return parts.Length == 4 && parts.All(p =>
            p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit) && int.Parse(p, CultureInfo.InvariantCulture) <= 255);
    }

    private static string? ToText(object? value) => value switch
    {
        null => null,
        string s => s,
        DateTime d => d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[A-Za-z]{2,}$")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"^([0-9A-Fa-f]{2}([:-])){5}[0-9A-Fa-f]{2}$|^[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}$|^[0-9A-Fa-f]{12}$")]
    private static partial Regex MacRegex();

    [GeneratedRegex(@"^[A-Za-z]{1,6}-?[0-9]{4,}$")]
    private static partial Regex SerialRegex();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9.-]*\\[A-Za-z0-9._-]+$")]
    private static partial Regex LoginRegex();

    private sealed class ColumnState
    {
        private readonly HashSet<string> _distinct = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ValuePattern, long> _patterns = [];
        private readonly List<string> _samples = [];
        private long _nulls;
        private long _present;

        public void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                _nulls++;
                return;
            }

            _present++;
            var trimmed = value.Trim();
            if (_distinct.Add(trimmed) && _samples.Count < SampleCount)
            {
                _samples.Add(value);
            }

            foreach (var pattern in Match(trimmed))
            {
                _patterns[pattern] = _patterns.GetValueOrDefault(pattern) + 1;
            }
        }

        public ColumnProfile ToProfile(string column, long rowCount)
        {
            // A column seen in only some rows counts the missing rows as nulls.
            var nulls = _nulls + Math.Max(0, rowCount - _nulls - _present);
            var shares = _patterns.ToDictionary(p => p.Key, p => _present == 0 ? 0 : (double)p.Value / _present);
            return new ColumnProfile(column, rowCount, nulls, _distinct.Count, shares, _samples);
        }
    }
}

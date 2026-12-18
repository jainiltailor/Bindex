using System.Globalization;

namespace Bindex.Core.Discovery;

/// <summary>One column somewhere in the connected estate.</summary>
public sealed record ColumnRef(string Source, string SourceObject, string Column)
{
    public override string ToString() => $"{Source}:{SourceObject}.{Column}";
}

/// <summary>The distinct, normalised values seen in one column, and whether it can serve as a key.</summary>
public sealed record ColumnValues(ColumnRef Column, IReadOnlySet<string> Values, long RowCount, long NullCount)
{
    /// <summary>Every row has a value and no value repeats.</summary>
    public bool IsCandidateKey => RowCount > 0 && NullCount == 0 && Values.Count == RowCount;

    public bool IsAllWholeNumbers => Values.Count > 0 && Values.All(v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _));
}

/// <summary>A likely hidden foreign key: most values of <see cref="Dependent"/> appear in the key column <see cref="Referenced"/>.</summary>
public sealed record LinkSuggestion(
    ColumnRef Dependent,
    ColumnRef Referenced,
    double Containment,
    int DependentDistinct,
    int Matched,
    IReadOnlyList<string> UnmatchedExamples)
{
    public string Describe() =>
        $"{Containment:P0} of the {DependentDistinct} distinct values in {Dependent} appear in {Referenced}, which is unique: it is probably a reference to it.";
}

/// <summary>
/// Finds hidden foreign keys by value overlap (inclusion dependencies): for every pair of columns, if most
/// distinct values of one appear in another column whose values are unique, the first very likely refers
/// to the second. Values are compared trimmed and case-insensitively, as people would read them.
/// </summary>
public static class InclusionDependencyFinder
{
    public sealed record Options(double MinContainment = 0.8, int MinDistinctValues = 5, int MinValueLength = 3, int MaxUnmatchedExamples = 5);

    public static IReadOnlyList<LinkSuggestion> Find(IReadOnlyList<ColumnValues> columns, Options? options = null)
    {
        ArgumentNullException.ThrowIfNull(columns);
        options ??= new Options();

        var keys = columns.Where(c => c.IsCandidateKey && c.Values.Count >= options.MinDistinctValues).ToList();
        var suggestions = new List<LinkSuggestion>();

        foreach (var dependent in columns)
        {
            // Very short text codes overlap by chance; numeric ids are judged by their names below instead.
            if (dependent.Values.Count < options.MinDistinctValues
                || (!dependent.IsAllWholeNumbers && dependent.Values.Average(v => v.Length) < options.MinValueLength))
            {
                continue;
            }

            foreach (var key in keys)
            {
                if (key.Column == dependent.Column || SameObject(key.Column, dependent.Column))
                {
                    continue;
                }

                // Small whole numbers (row ids, counts) overlap by accident; only pair them when the names agree.
                if (dependent.IsAllWholeNumbers && key.IsAllWholeNumbers && !NamesAgree(dependent.Column.Column, key.Column.Column, key.Column.SourceObject))
                {
                    continue;
                }

                var matched = dependent.Values.Count(key.Values.Contains);
                var containment = (double)matched / dependent.Values.Count;
                if (containment < options.MinContainment)
                {
                    continue;
                }

                var unmatched = dependent.Values.Where(v => !key.Values.Contains(v)).Order(StringComparer.Ordinal).Take(options.MaxUnmatchedExamples).ToList();
                suggestions.Add(new LinkSuggestion(dependent.Column, key.Column, containment, dependent.Values.Count, matched, unmatched));
            }
        }

        return [.. suggestions
            .OrderByDescending(s => s.Containment)
            .ThenByDescending(s => s.Matched)
            .ThenBy(s => s.Dependent.ToString(), StringComparer.Ordinal)
            .ThenBy(s => s.Referenced.ToString(), StringComparer.Ordinal)];
    }

    /// <summary>The comparison form of a value: trimmed and upper-case.</summary>
    public static string? Normalise(object? value)
    {
        var text = Expressions.Values.ToText(value)?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.ToUpperInvariant();
    }

    private static bool SameObject(ColumnRef a, ColumnRef b) =>
        a.Source == b.Source && string.Equals(a.SourceObject, b.SourceObject, StringComparison.OrdinalIgnoreCase);

    private static bool NamesAgree(string dependent, string key, string keyObject)
    {
        static string Squash(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        var d = Squash(dependent);
        var k = Squash(key);
        var o = Squash(keyObject.Split('.').Last()).TrimEnd('S');
        return d == k || d.Contains(k, StringComparison.Ordinal) || (k == "ID" && d.StartsWith(o, StringComparison.Ordinal));
    }
}

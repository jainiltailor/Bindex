using System.Globalization;

namespace Bindex.Core.Expressions;

/// <summary>Conversions shared by the expression language. Text forms are always culture-invariant.</summary>
public static class Values
{
    public static string? ToText(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        double d when d == Math.Floor(d) && Math.Abs(d) < 1e15 => ((long)d).ToString(CultureInfo.InvariantCulture),
        DateTime dt => dt.TimeOfDay == TimeSpan.Zero
            ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : dt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    /// <summary>True for true, non-zero numbers and the texts "true", "1", "yes", "y" (any case).</summary>
    public static bool Truthy(object? value) => value switch
    {
        null => false,
        bool b => b,
        string s => s.Trim().ToUpperInvariant() is "TRUE" or "1" or "YES" or "Y",
        byte or short or int or long or float or double or decimal => Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0,
        _ => true,
    };

    public static double ToNumber(object? value) => value switch
    {
        null => throw new ExpressionException("Cannot use null as a number."),
        bool b => b ? 1 : 0,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        string s => throw new ExpressionException($"'{s}' is not a number."),
        _ => Convert.ToDouble(value, CultureInfo.InvariantCulture),
    };

    /// <summary>Numbers compare numerically, booleans as booleans, everything else as exact text.</summary>
    public static bool AreEqual(object? left, object? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (BothNumeric(left, right))
        {
            return ToNumber(left).Equals(ToNumber(right));
        }

        if (left is bool || right is bool)
        {
            return Truthy(left) == Truthy(right);
        }

        return string.Equals(ToText(left), ToText(right), StringComparison.Ordinal);
    }

    public static int Compare(object? left, object? right)
    {
        if (left is null || right is null)
        {
            throw new ExpressionException("Cannot compare null with < or >.");
        }

        if (BothNumeric(left, right))
        {
            return ToNumber(left).CompareTo(ToNumber(right));
        }

        return string.CompareOrdinal(ToText(left), ToText(right));
    }

    // A value counts as numeric for comparison when it is a number, or numeric text compared with a number.
    private static bool IsNumeric(object value) => value is byte or short or int or long or float or double or decimal;

    private static bool BothNumeric(object left, object right) =>
        (IsNumeric(left) && (IsNumeric(right) || IsNumericText(right)))
        || (IsNumeric(right) && IsNumericText(left));

    private static bool IsNumericText(object value) =>
        value is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
}

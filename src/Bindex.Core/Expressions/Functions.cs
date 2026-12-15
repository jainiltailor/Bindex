using System.Globalization;

namespace Bindex.Core.Expressions;

/// <summary>
/// The only functions an expression can call. Every one is pure and null-safe: a null input gives
/// a null result unless the function exists to handle nulls (coalesce, is_null, is_empty).
/// </summary>
public static class Functions
{
    private sealed record Definition(int MinArgs, int MaxArgs, Func<object?[], object?> Body, string Help);

    private static readonly Dictionary<string, Definition> All = new(StringComparer.OrdinalIgnoreCase)
    {
        ["lower"] = new(1, 1, a => Text(a[0])?.ToLowerInvariant(), "lower(text): lower-case"),
        ["upper"] = new(1, 1, a => Text(a[0])?.ToUpperInvariant(), "upper(text): upper-case"),
        ["trim"] = new(1, 1, a => Text(a[0])?.Trim(), "trim(text): remove leading and trailing spaces"),
        ["concat"] = new(1, 32, a => a.Any(v => v is null) ? null : string.Concat(a.Select(Text)), "concat(a, b, ...): join texts; null if any part is null"),
        ["coalesce"] = new(1, 32, a => a.FirstOrDefault(v => v is not null && !(v is string s && s.Trim().Length == 0)), "coalesce(a, b, ...): first non-blank value"),
        ["replace"] = new(3, 3, a => Text(a[0])?.Replace(Text(a[1]) ?? string.Empty, Text(a[2]) ?? string.Empty, StringComparison.Ordinal), "replace(text, find, with)"),
        ["substring"] = new(2, 3, Substring, "substring(text, start, length?): 0-based start"),
        ["split_part"] = new(3, 3, SplitPart, "split_part(text, separator, index): 1-based part, null if missing"),
        ["digits"] = new(1, 1, a => Text(a[0]) is { } s ? new string(s.Where(char.IsAsciiDigit).ToArray()) : null, "digits(text): keep only 0-9"),
        ["starts_with"] = new(2, 2, a => Text(a[0])?.StartsWith(Text(a[1]) ?? string.Empty, StringComparison.OrdinalIgnoreCase), "starts_with(text, prefix): case-insensitive"),
        ["ends_with"] = new(2, 2, a => Text(a[0])?.EndsWith(Text(a[1]) ?? string.Empty, StringComparison.OrdinalIgnoreCase), "ends_with(text, suffix): case-insensitive"),
        ["contains"] = new(2, 2, a => Text(a[0])?.Contains(Text(a[1]) ?? string.Empty, StringComparison.OrdinalIgnoreCase), "contains(text, part): case-insensitive"),
        ["is_null"] = new(1, 1, a => a[0] is null, "is_null(value)"),
        ["is_empty"] = new(1, 1, a => a[0] is null || (a[0] is string s && s.Trim().Length == 0), "is_empty(value): null or blank"),
        ["to_text"] = new(1, 1, a => Text(a[0]), "to_text(value)"),
        ["norm_email"] = new(1, 1, a => Normalize.Email(Text(a[0])), "norm_email(text): trimmed, lower-case, null if not an email"),
        ["norm_mac"] = new(1, 1, a => Normalize.Mac(Text(a[0])), "norm_mac(text): 12 lower-case hex digits, null if not a MAC"),
        ["norm_login"] = new(1, 1, a => Normalize.Login(Text(a[0])), "norm_login(text): DOMAIN\\user upper-case, trimmed"),
        ["norm_date"] = new(1, 1, a => Normalize.Date(a[0]), "norm_date(value): yyyy-MM-dd, null if not a date"),
    };

    public static IEnumerable<string> Names => All.Keys.Order(StringComparer.Ordinal);

    public static string Help(string name) => All.TryGetValue(name, out var d) ? d.Help : string.Empty;

    internal static Func<object?[], object?> Resolve(string name, int argumentCount, int position)
    {
        if (!All.TryGetValue(name, out var definition))
        {
            throw new ExpressionException($"Unknown function '{name}'. Available: {string.Join(", ", Names)}.", position);
        }

        if (argumentCount < definition.MinArgs || argumentCount > definition.MaxArgs)
        {
            var expected = definition.MinArgs == definition.MaxArgs
                ? definition.MinArgs.ToString(CultureInfo.InvariantCulture)
                : $"{definition.MinArgs} to {definition.MaxArgs}";
            throw new ExpressionException($"Function '{name}' takes {expected} argument(s), not {argumentCount}.", position);
        }

        return definition.Body;
    }

    private static string? Text(object? value) => Values.ToText(value);

    private static string? Substring(object?[] a)
    {
        if (Text(a[0]) is not { } s)
        {
            return null;
        }

        var start = Math.Clamp((int)Values.ToNumber(a[1]), 0, s.Length);
        var length = a.Length > 2 ? Math.Clamp((int)Values.ToNumber(a[2]), 0, s.Length - start) : s.Length - start;
        return s.Substring(start, length);
    }

    private static string? SplitPart(object?[] a)
    {
        if (Text(a[0]) is not { } s || Text(a[1]) is not { Length: > 0 } separator)
        {
            return null;
        }

        var index = (int)Values.ToNumber(a[2]);
        var parts = s.Split(separator);
        return index >= 1 && index <= parts.Length ? parts[index - 1] : null;
    }
}

/// <summary>Canonical forms for strong keys. Shared by expressions and identity resolution.</summary>
public static class Normalize
{
    public static string? Email(string? value)
    {
        var v = value?.Trim().ToLowerInvariant();
        return v is { Length: > 3 } && v.Count(c => c == '@') == 1 && v.IndexOf('@', StringComparison.Ordinal) > 0
            && v.LastIndexOf('.') > v.IndexOf('@', StringComparison.Ordinal) && !v.Any(char.IsWhiteSpace)
            ? v
            : null;
    }

    public static string? Mac(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var hex = new string(value.Where(char.IsAsciiHexDigit).ToArray()).ToLowerInvariant();
        var separatorsOnly = value.Trim().All(c => char.IsAsciiHexDigit(c) || c is ':' or '-' or '.');
        return hex.Length == 12 && separatorsOnly ? hex : null;
    }

    public static string? Login(string? value)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) ? null : v.ToUpperInvariant();
    }

    public static string? Date(object? value) => value switch
    {
        null => null,
        DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        string s when DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            => parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => null,
    };
}

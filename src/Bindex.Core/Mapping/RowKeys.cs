using System.Security.Cryptography;
using System.Text;
using Bindex.Connectors;
using Bindex.Core.Expressions;

namespace Bindex.Core.Mapping;

/// <summary>
/// Builds the key that identifies a source row in provenance. The key is stored, so it must be unique
/// within its object and short enough for the store.
/// </summary>
public static class RowKeys
{
    /// <summary>Longest key stored as readable text; longer keys are stored as a hash of their content.</summary>
    public const int MaxReadableLength = 400;

    private const string HashPrefix = "sha256:";

    /// <summary>
    /// A single key column is used as it is. Composite keys join their parts with "|", escaping "\" and "|"
    /// inside values and writing a missing part as "\0", so different parts never produce the same key.
    /// Rows without a key are identified by all their values. Keys longer than <see cref="MaxReadableLength"/>
    /// become "sha256:" and the hash of the joined form.
    /// </summary>
    public static string For(SourceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var parts = (row.Key.Count == 0 ? row.Values.Values : row.Key.Values).Select(Values.ToText).ToList();

        var key = parts.Count == 1 && parts[0] is { } single
            ? single
            : string.Join('|', parts.Select(Escape));

        return key.Length <= MaxReadableLength
            ? key
            : HashPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    private static string Escape(string? part) =>
        part is null ? "\\0" : part.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal);
}

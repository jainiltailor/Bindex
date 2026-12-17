using System.Security.Cryptography;
using System.Text;
using Bindex.Connectors;
using Bindex.Core.Mapping;

namespace Bindex.Pipeline;

/// <summary>
/// A hash of exactly the columns a mapping reads (object, column, declared type). Adding unrelated
/// columns leaves it unchanged; renaming, dropping or retyping a mapped column changes it.
/// </summary>
public static class SchemaFingerprint
{
    public static string Compute(CompiledMapping mapping, SourceSchema schema)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(schema);

        var lines = new List<string>();
        foreach (var (target, columns) in ReferencedColumns(mapping))
        {
            var discovered = schema.Objects.FirstOrDefault(o => string.Equals(o.Ref.ToString(), target.ToString(), StringComparison.OrdinalIgnoreCase));
            foreach (var column in columns)
            {
                var found = discovered?.Columns.FirstOrDefault(c => string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase));
                lines.Add($"{target}|{column.ToUpperInvariant()}|{found?.DataType ?? "<missing>"}");
            }
        }

        lines.Sort(StringComparer.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }

    public static IReadOnlyDictionary<SourceObjectRef, IReadOnlySet<string>> ReferencedColumns(CompiledMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var result = new Dictionary<SourceObjectRef, HashSet<string>>();

        void Add(SourceObjectRef target, IEnumerable<Core.Expressions.Expression?> expressions)
        {
            if (!result.TryGetValue(target, out var set))
            {
                result[target] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            foreach (var expression in expressions.Where(e => e is not null))
            {
                set.UnionWith(expression!.Columns);
            }
        }

        foreach (var e in mapping.Entities)
        {
            Add(e.From, [e.Key, e.DisplayName, e.Status, e.Where, .. e.Match.Values, .. e.Attributes.Values]);
        }

        foreach (var r in mapping.Relationships)
        {
            Add(r.FromObject, [r.From.Value, r.To.Value, r.Where, .. r.Properties.Values]);
        }

        foreach (var g in mapping.Grants)
        {
            Add(g.FromObject, [g.Principal.Value, g.Resource.Value, g.Privilege, g.Scope, g.Where]);
        }

        return result.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value);
    }
}

using System.Globalization;
using System.Text;

namespace Bindex.Connectors.SqlServer;

/// <summary>Builds the read-only T-SQL statements the connector runs. Pure functions, easy to test and to show a DBA.</summary>
public static class SqlText
{
    /// <summary>Quotes an identifier with square brackets, escaping any closing bracket.</summary>
    public static string Quote(string identifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        return "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";
    }

    /// <summary>The schema-qualified, quoted name of a source object.</summary>
    public static string QualifiedName(SourceObjectRef source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Schema is null ? Quote(source.Name) : $"{Quote(source.Schema)}.{Quote(source.Name)}";
    }

    /// <summary>
    /// A keyset-paged SELECT: the next <c>@pageSize</c> rows after the last key seen, ordered by the key.
    /// With <paramref name="afterKey"/> false it reads the first page. Key values bind as @k0, @k1, ...
    /// </summary>
    public static string KeysetPage(SourceObjectRef source, IReadOnlyList<string> columns, IReadOnlyList<string> keyColumns, bool afterKey)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(keyColumns);
        if (keyColumns.Count == 0)
        {
            throw new ArgumentException("Keyset paging needs at least one key column.", nameof(keyColumns));
        }

        var sql = new StringBuilder();
        sql.Append("SELECT TOP (@pageSize) ")
            .Append(string.Join(", ", columns.Select(Quote)))
            .Append(" FROM ")
            .Append(QualifiedName(source));

        if (afterKey)
        {
            // (k0 > @k0) OR (k0 = @k0 AND k1 > @k1) OR ... : row-value comparison spelled out for T-SQL.
            var clauses = new List<string>();
            for (var i = 0; i < keyColumns.Count; i++)
            {
                var parts = new List<string>();
                for (var j = 0; j < i; j++)
                {
                    parts.Add(string.Create(CultureInfo.InvariantCulture, $"{Quote(keyColumns[j])} = @k{j}"));
                }

                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{Quote(keyColumns[i])} > @k{i}"));
                clauses.Add("(" + string.Join(" AND ", parts) + ")");
            }

            sql.Append(" WHERE ").Append(string.Join(" OR ", clauses));
        }

        sql.Append(" ORDER BY ").Append(string.Join(", ", keyColumns.Select(Quote))).Append(';');
        return sql.ToString();
    }

    /// <summary>A single streaming SELECT for objects without a key (views, heaps).</summary>
    public static string FullScan(SourceObjectRef source, IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return $"SELECT {string.Join(", ", columns.Select(Quote))} FROM {QualifiedName(source)};";
    }

    /// <summary>Tables and views with their columns and approximate row counts.</summary>
    public const string ObjectsAndColumns = """
        SELECT s.name AS schema_name, o.name AS object_name, o.type AS object_type,
               c.name AS column_name, t.name AS type_name, c.is_nullable, c.column_id,
               (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = o.object_id AND p.index_id IN (0, 1)) AS row_count
        FROM sys.objects o
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        JOIN sys.columns c ON c.object_id = o.object_id
        JOIN sys.types t ON t.user_type_id = c.user_type_id
        WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0
        ORDER BY s.name, o.name, c.column_id;
        """;

    /// <summary>Primary key columns in key order.</summary>
    public const string PrimaryKeys = """
        SELECT s.name AS schema_name, o.name AS object_name, c.name AS column_name, ic.key_ordinal
        FROM sys.indexes i
        JOIN sys.objects o ON o.object_id = i.object_id
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.is_primary_key = 1 AND o.is_ms_shipped = 0
        ORDER BY s.name, o.name, ic.key_ordinal;
        """;

    /// <summary>Declared foreign keys, one row per column pair.</summary>
    public const string ForeignKeys = """
        SELECT fk.name AS fk_name, ps.name AS schema_name, po.name AS object_name, pc.name AS column_name,
               rs.name AS ref_schema, ro.name AS ref_object, rc.name AS ref_column, fkc.constraint_column_id
        FROM sys.foreign_keys fk
        JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
        JOIN sys.objects po ON po.object_id = fkc.parent_object_id
        JOIN sys.schemas ps ON ps.schema_id = po.schema_id
        JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
        JOIN sys.objects ro ON ro.object_id = fkc.referenced_object_id
        JOIN sys.schemas rs ON rs.schema_id = ro.schema_id
        JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
        ORDER BY fk.name, fkc.constraint_column_id;
        """;
}

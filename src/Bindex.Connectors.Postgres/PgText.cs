using System.Text;

namespace Bindex.Connectors.Postgres;

/// <summary>Builds the read-only SQL statements the PostgreSQL connector runs.</summary>
public static class PgText
{
    /// <summary>Quotes an identifier with double quotes, escaping embedded quotes.</summary>
    public static string Quote(string identifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        return "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    public static string QualifiedName(SourceObjectRef source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Schema is null ? Quote(source.Name) : $"{Quote(source.Schema)}.{Quote(source.Name)}";
    }

    /// <summary>A keyset-paged SELECT using PostgreSQL row-value comparison. Key values bind as @k0, @k1, ...</summary>
    public static string KeysetPage(SourceObjectRef source, IReadOnlyList<string> columns, IReadOnlyList<string> keyColumns, bool afterKey)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(keyColumns);
        if (keyColumns.Count == 0)
        {
            throw new ArgumentException("Keyset paging needs at least one key column.", nameof(keyColumns));
        }

        var keys = string.Join(", ", keyColumns.Select(Quote));
        var sql = new StringBuilder()
            .Append("SELECT ").Append(string.Join(", ", columns.Select(Quote)))
            .Append(" FROM ").Append(QualifiedName(source));

        if (afterKey)
        {
            var parameters = string.Join(", ", Enumerable.Range(0, keyColumns.Count).Select(i => $"@k{i}"));
            sql.Append(" WHERE (").Append(keys).Append(") > (").Append(parameters).Append(')');
        }

        return sql.Append(" ORDER BY ").Append(keys).Append(" LIMIT @pageSize;").ToString();
    }

    public static string FullScan(SourceObjectRef source, IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return $"SELECT {string.Join(", ", columns.Select(Quote))} FROM {QualifiedName(source)};";
    }

    /// <summary>Tables, views and their columns, with the planner's row estimate (null when never analysed).</summary>
    public const string ObjectsAndColumns = """
        SELECT n.nspname, c.relname, a.attname, format_type(a.atttypid, a.atttypmod), NOT a.attnotnull, a.attnum,
               CASE WHEN c.reltuples < 0 THEN NULL ELSE c.reltuples::bigint END
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
        WHERE c.relkind IN ('r', 'v', 'm', 'p')
          AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_toast%'
        ORDER BY n.nspname, c.relname, a.attnum;
        """;

    /// <summary>Primary key columns in key order.</summary>
    public const string PrimaryKeys = """
        SELECT n.nspname, c.relname, a.attname, k.ord
        FROM pg_constraint con
        JOIN pg_class c ON c.oid = con.conrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        CROSS JOIN LATERAL unnest(con.conkey) WITH ORDINALITY AS k(attnum, ord)
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k.attnum
        WHERE con.contype = 'p'
        ORDER BY n.nspname, c.relname, k.ord;
        """;

    /// <summary>Declared foreign keys, one row per column pair.</summary>
    public const string ForeignKeys = """
        SELECT con.conname, n.nspname, c.relname, a.attname, rn.nspname, rc.relname, ra.attname, k.ord
        FROM pg_constraint con
        JOIN pg_class c ON c.oid = con.conrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_class rc ON rc.oid = con.confrelid
        JOIN pg_namespace rn ON rn.oid = rc.relnamespace
        CROSS JOIN LATERAL unnest(con.conkey, con.confkey) WITH ORDINALITY AS k(attnum, refattnum, ord)
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k.attnum
        JOIN pg_attribute ra ON ra.attrelid = rc.oid AND ra.attnum = k.refattnum
        WHERE con.contype = 'f'
        ORDER BY con.conname, k.ord;
        """;
}

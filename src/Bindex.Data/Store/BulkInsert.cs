using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using NpgsqlTypes;

namespace Bindex.Data.Store;

/// <summary>
/// Writes newly added rows with PostgreSQL's binary COPY instead of row-by-row INSERTs. A first load of a large
/// estate adds millions of rows; COPY writes them many times faster. Columns, names and value conversions come from
/// the EF Core model, so the result is exactly what <c>SaveChanges</c> would have written.
/// </summary>
internal static class BulkInsert
{
    /// <summary>Tables in foreign-key order: anything a row refers to is written before it.</summary>
    private static readonly Type[] Order =
    [
        typeof(SourceSystem), typeof(CanonicalEntity), typeof(EntityVersion), typeof(SourceRecord),
        typeof(Edge), typeof(AccessGrant), typeof(Evidence), typeof(AuditEvent),
    ];

    /// <summary>
    /// Copies every tracked row in the <c>Added</c> state whose type is one of the bulk types, then stops tracking it.
    /// Call inside the caller's transaction, before <c>SaveChanges</c> writes whatever else changed.
    /// </summary>
    public static async Task<long> CopyAddedAsync(DbContext db, CancellationToken ct)
    {
        var added = db.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added && Array.IndexOf(Order, e.Metadata.ClrType) >= 0)
            .GroupBy(e => e.Metadata.ClrType)
            .ToDictionary(g => g.Key, g => g.ToList());
        long written = 0;
        foreach (var type in Order)
        {
            if (added.TryGetValue(type, out var entries))
            {
                written += await CopyAsync(db, entries, ct);
                foreach (var entry in entries)
                {
                    entry.State = EntityState.Detached;
                }
            }
        }

        return written;
    }

    /// <summary>Copies the given objects of one mapped type. They must not be tracked as Added afterwards.</summary>
    public static async Task<long> CopyAsync<T>(DbContext db, IReadOnlyCollection<T> rows, CancellationToken ct)
        where T : class
    {
        var entityType = db.Model.FindEntityType(typeof(T)) ?? throw new InvalidOperationException($"{typeof(T).Name} is not mapped.");
        return await CopyRowsAsync(db, entityType, rows.Cast<object>(), ct);
    }

    private static Task<long> CopyAsync(DbContext db, List<EntityEntry> entries, CancellationToken ct) =>
        CopyRowsAsync(db, entries[0].Metadata, entries.Select(e => e.Entity), ct);

    private static async Task<long> CopyRowsAsync(DbContext db, IEntityType entityType, IEnumerable<object> rows, CancellationToken ct)
    {
        var table = StoreObjectIdentifier.Table(entityType.GetTableName()!, entityType.GetSchema());
        var columns = entityType.GetProperties()
            .Where(p => !(p.ValueGenerated == ValueGenerated.OnAdd && p.ClrType == typeof(long)))
            .Select(p => new Column(p, p.GetColumnName(table)!, DbTypeOf(p.GetColumnType(table))))
            .ToList();

        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var target = table.Schema is null ? Quote(table.Name) : $"{Quote(table.Schema)}.{Quote(table.Name)}";
        var copy = $"COPY {target} ({string.Join(", ", columns.Select(c => Quote(c.Name)))}) FROM STDIN (FORMAT BINARY)";
        long count = 0;
        await using (var importer = await connection.BeginBinaryImportAsync(copy, ct))
        {
            foreach (var row in rows)
            {
                await importer.StartRowAsync(ct);
                foreach (var column in columns)
                {
                    var value = column.Property.GetGetter().GetClrValueUsingContainingEntity(row);
                    var converter = column.Property.GetTypeMapping().Converter;
                    if (value is not null && converter is not null)
                    {
                        value = converter.ConvertToProvider(value);
                    }

                    if (value is null)
                    {
                        await importer.WriteNullAsync(ct);
                    }
                    else
                    {
                        await importer.WriteAsync(value, column.Type, ct);
                    }
                }

                count++;
            }

            await importer.CompleteAsync(ct);
        }

        return count;
    }

    private static string Quote(string? name) => name is null ? string.Empty : $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static NpgsqlDbType DbTypeOf(string columnType)
    {
        var bare = columnType.Split('(')[0].Trim().ToLowerInvariant();
        return bare switch
        {
            "uuid" => NpgsqlDbType.Uuid,
            "text" => NpgsqlDbType.Text,
            "character varying" => NpgsqlDbType.Varchar,
            "jsonb" => NpgsqlDbType.Jsonb,
            "timestamp with time zone" => NpgsqlDbType.TimestampTz,
            "integer" => NpgsqlDbType.Integer,
            "bigint" => NpgsqlDbType.Bigint,
            "smallint" => NpgsqlDbType.Smallint,
            "double precision" => NpgsqlDbType.Double,
            "boolean" => NpgsqlDbType.Boolean,
            "bytea" => NpgsqlDbType.Bytea,
            "date" => NpgsqlDbType.Date,
            _ => throw new NotSupportedException($"Bulk insert does not support column type '{columnType}'."),
        };
    }

    private sealed record Column(IProperty Property, string Name, NpgsqlDbType Type);
}

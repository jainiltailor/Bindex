using System.Data;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bindex.Connectors.SqlServer;

/// <summary>Settings for one SQL Server source. The login should be read-only (db_datareader).</summary>
public sealed record SqlServerConnectorOptions(string ConnectionString)
{
    public const string ApplicationName = "Bindex";
}

/// <summary>
/// Read-only connector for Microsoft SQL Server. It only ever runs the SELECT statements built by
/// <see cref="SqlText"/>, logs each statement's text, and applies a timeout to every query.
/// </summary>
public sealed partial class SqlServerConnector : IConnector
{
    private readonly string _connectionString;
    private readonly ILogger<SqlServerConnector> _logger;

    public SqlServerConnector(SqlServerConnectorOptions options, ILogger<SqlServerConnector>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _connectionString = new SqlConnectionStringBuilder(options.ConnectionString)
        {
            ApplicationName = SqlServerConnectorOptions.ApplicationName,
            ApplicationIntent = ApplicationIntent.ReadOnly,
        }.ConnectionString;
        _logger = logger ?? NullLogger<SqlServerConnector>.Instance;
    }

    public string Kind => "sqlserver";

    public async Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = CreateCommand(connection, "SELECT @@VERSION;", TimeSpan.FromSeconds(15));
            var version = (string?)await command.ExecuteScalarAsync(cancellationToken) ?? "unknown";
            var firstLine = version.Split('\n')[0].Trim();
            return new ConnectionTestResult(true, $"Connected to {connection.Database} on {firstLine}", stopwatch.Elapsed);
        }
        catch (SqlException ex)
        {
            return new ConnectionTestResult(false, ex.Message, stopwatch.Elapsed);
        }
    }

    public async Task<SourceSchema> DiscoverSchemaAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var timeout = TimeSpan.FromSeconds(60);

        var columns = new Dictionary<SourceObjectRef, List<SourceColumn>>();
        var rowCounts = new Dictionary<SourceObjectRef, long?>();
        await using (var command = CreateCommand(connection, SqlText.ObjectsAndColumns, timeout))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var key = new SourceObjectRef(reader.GetString(0), reader.GetString(1));
                if (!columns.TryGetValue(key, out var list))
                {
                    columns[key] = list = [];
                    rowCounts[key] = reader.IsDBNull(7) ? null : Convert.ToInt64(reader.GetValue(7), System.Globalization.CultureInfo.InvariantCulture);
                }

                list.Add(new SourceColumn(reader.GetString(3), reader.GetString(4), reader.GetBoolean(5), reader.GetInt32(6)));
            }
        }

        var primaryKeys = new Dictionary<SourceObjectRef, List<string>>();
        await using (var command = CreateCommand(connection, SqlText.PrimaryKeys, timeout))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var key = new SourceObjectRef(reader.GetString(0), reader.GetString(1));
                if (!primaryKeys.TryGetValue(key, out var list))
                {
                    primaryKeys[key] = list = [];
                }

                list.Add(reader.GetString(2));
            }
        }

        var foreignKeys = new Dictionary<SourceObjectRef, List<SourceForeignKey>>();
        await using (var command = CreateCommand(connection, SqlText.ForeignKeys, timeout))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            var pending = new Dictionary<string, (SourceObjectRef Owner, SourceObjectRef Target, List<string> Cols, List<string> RefCols)>();
            while (await reader.ReadAsync(cancellationToken))
            {
                var name = reader.GetString(0);
                if (!pending.TryGetValue(name, out var fk))
                {
                    fk = (new SourceObjectRef(reader.GetString(1), reader.GetString(2)),
                          new SourceObjectRef(reader.GetString(4), reader.GetString(5)), [], []);
                    pending[name] = fk;
                }

                fk.Cols.Add(reader.GetString(3));
                fk.RefCols.Add(reader.GetString(6));
            }

            foreach (var (name, fk) in pending)
            {
                if (!foreignKeys.TryGetValue(fk.Owner, out var list))
                {
                    foreignKeys[fk.Owner] = list = [];
                }

                list.Add(new SourceForeignKey(name, fk.Cols, fk.Target, fk.RefCols));
            }
        }

        var objects = columns
            .Select(kv => new SourceObject(
                kv.Key,
                kv.Value,
                primaryKeys.GetValueOrDefault(kv.Key) ?? [],
                foreignKeys.GetValueOrDefault(kv.Key) ?? [],
                rowCounts[kv.Key]))
            .OrderBy(o => o.Ref.ToString(), StringComparer.Ordinal)
            .ToList();

        return new SourceSchema(objects, DateTimeOffset.UtcNow);
    }

    public async IAsyncEnumerable<SourceRow> ExtractSnapshotAsync(
        SourceObjectRef source,
        ExtractOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);

        var schema = await DiscoverSchemaAsync(cancellationToken);
        var target = schema.Objects.SingleOrDefault(o => o.Ref == source)
            ?? throw new InvalidOperationException($"Source object {source} was not found.");
        var columns = target.Columns.OrderBy(c => c.Ordinal).Select(c => c.Name).ToList();

        await using var connection = await OpenAsync(cancellationToken);

        if (target.PrimaryKey.Count == 0)
        {
            await using var scan = CreateCommand(connection, SqlText.FullScan(source, columns), options.EffectiveTimeout);
            await using var reader = await scan.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                yield return ReadRow(reader, source, columns, []);
            }

            yield break;
        }

        object?[]? lastKey = null;
        while (true)
        {
            var sql = SqlText.KeysetPage(source, columns, target.PrimaryKey, afterKey: lastKey is not null);
            await using var command = CreateCommand(connection, sql, options.EffectiveTimeout);
            command.Parameters.Add(new SqlParameter("@pageSize", SqlDbType.Int) { Value = options.PageSize });
            for (var i = 0; lastKey is not null && i < lastKey.Length; i++)
            {
                command.Parameters.AddWithValue($"@k{i}", lastKey[i] ?? DBNull.Value);
            }

            var count = 0;
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    var row = ReadRow(reader, source, columns, target.PrimaryKey);
                    lastKey = target.PrimaryKey.Select(k => row.Key[k]).ToArray();
                    count++;
                    yield return row;
                }
            }

            if (count < options.PageSize)
            {
                yield break;
            }
        }
    }

    private static SourceRow ReadRow(SqlDataReader reader, SourceObjectRef source, List<string> columns, IReadOnlyList<string> keyColumns)
    {
        var values = new Dictionary<string, object?>(columns.Count, StringComparer.Ordinal);
        for (var i = 0; i < columns.Count; i++)
        {
            values[columns[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        }

        var key = keyColumns.ToDictionary(k => k, k => values[k], StringComparer.Ordinal);
        return new SourceRow(source, key, values);
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private SqlCommand CreateCommand(SqlConnection connection, string sql, TimeSpan timeout)
    {
        LogQuery(_logger, sql);
#pragma warning disable CA2100 // Statements come only from SqlText, which quotes every identifier; values are parameters.
        return new SqlCommand(sql, connection) { CommandTimeout = (int)Math.Ceiling(timeout.TotalSeconds) };
#pragma warning restore CA2100
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "SQL Server source query: {Sql}")]
    private static partial void LogQuery(ILogger logger, string sql);
}

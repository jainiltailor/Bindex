using System.Text.Json;
using Bindex.Connectors;
using Bindex.Connectors.Csv;
using Bindex.Connectors.Postgres;
using Bindex.Connectors.SqlServer;
using Bindex.Data.Store;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bindex.Pipeline;

/// <summary>Non-secret settings a CSV source needs.</summary>
public sealed record CsvSourceSettings(string Path, IReadOnlyList<string>? KeyColumns = null, string Delimiter = ",");

/// <summary>Builds the right connector for a registered source. Connection strings come from configuration only.</summary>
public sealed class ConnectorFactory(IConfiguration configuration, ILoggerFactory? loggerFactory = null)
{
    public static readonly IReadOnlyList<string> SupportedKinds = ["sqlserver", "postgres", "csv"];

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;

    public IConnector Create(SourceSystem source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Kind switch
        {
            "sqlserver" => new SqlServerConnector(new SqlServerConnectorOptions(ConnectionString(source)), _loggers.CreateLogger<SqlServerConnector>()),
            "postgres" => new PostgresConnector(new PostgresConnectorOptions(ConnectionString(source)), _loggers.CreateLogger<PostgresConnector>()),
            "csv" => CreateCsv(source),
            _ => throw new InvalidOperationException($"Unknown source kind '{source.Kind}'. Supported: {string.Join(", ", SupportedKinds)}."),
        };
    }

    public static CsvSourceSettings ReadCsvSettings(string settingsJson) =>
        JsonSerializer.Deserialize<CsvSourceSettings>(settingsJson, JsonOptions)
            ?? throw new InvalidOperationException("CSV source settings are missing.");

    private static CsvConnector CreateCsv(SourceSystem source)
    {
        var settings = ReadCsvSettings(source.Settings);
        if (string.IsNullOrWhiteSpace(settings.Path))
        {
            throw new InvalidOperationException($"CSV source '{source.Name}' has no path.");
        }

        return new CsvConnector(new CsvConnectorOptions(settings.Path, settings.KeyColumns, settings.Delimiter is { Length: 1 } d ? d[0] : ','));
    }

    private string ConnectionString(SourceSystem source)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionRef))
        {
            throw new InvalidOperationException($"Source '{source.Name}' has no connection reference.");
        }

        return configuration[source.ConnectionRef]
            ?? throw new InvalidOperationException(
                $"Configuration key '{source.ConnectionRef}' for source '{source.Name}' is not set. " +
                $"Set it as an environment variable ({source.ConnectionRef.Replace(":", "__", StringComparison.Ordinal)}) or in a secret store.");
    }
}

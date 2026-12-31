using System.Text.Json;
using Bindex.Connectors;
using Bindex.Connectors.Csv;
using Bindex.Connectors.Postgres;
using Bindex.Connectors.Rest;
using Bindex.Connectors.SqlServer;
using Bindex.Data.Store;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bindex.Pipeline;

/// <summary>Non-secret settings a CSV source needs.</summary>
public sealed record CsvSourceSettings(string Path, IReadOnlyList<string>? KeyColumns = null, string Delimiter = ",");

/// <summary>Non-secret settings a REST/JSON source needs. The bearer token, if any, comes from the connection reference.</summary>
public sealed record RestSourceSettings(string BaseUrl, IReadOnlyList<RestObjectSettings> Objects, int MaxPages = 10_000, bool AllowHttp = false);

/// <summary>One collection of a REST source.</summary>
public sealed record RestObjectSettings(
    string Name, string Path, string ItemsPath, IReadOnlyList<string> Key, string? NextLinkPath = null, string? ForEach = null, IReadOnlyList<string>? ParentFields = null);

/// <summary>Builds the right connector for a registered source. Connection strings come from configuration only.</summary>
public sealed class ConnectorFactory(IConfiguration configuration, ILoggerFactory? loggerFactory = null)
{
    public static readonly IReadOnlyList<string> SupportedKinds = ["sqlserver", "postgres", "csv", "rest", "entra"];

    /// <summary>One shared client for REST sources; each request sets its own timeout.</summary>
    private static readonly HttpClient RestClient = new() { Timeout = Timeout.InfiniteTimeSpan };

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
            "rest" => CreateRest(source),
            "entra" => CreateEntra(source),
            _ => throw new InvalidOperationException($"Unknown source kind '{source.Kind}'. Supported: {string.Join(", ", SupportedKinds)}."),
        };
    }

    public static CsvSourceSettings ReadCsvSettings(string settingsJson) =>
        JsonSerializer.Deserialize<CsvSourceSettings>(settingsJson, JsonOptions)
            ?? throw new InvalidOperationException("CSV source settings are missing.");

    public static EntraIdSettings ReadEntraSettings(string settingsJson) =>
        JsonSerializer.Deserialize<EntraIdSettings>(settingsJson, JsonOptions)
            ?? throw new InvalidOperationException("Entra ID source settings are missing.");

    private RestConnector CreateEntra(SourceSystem source)
    {
        var settings = ReadEntraSettings(source.Settings);
        if (string.IsNullOrWhiteSpace(settings.TenantId) || string.IsNullOrWhiteSpace(settings.ClientId))
        {
            throw new InvalidOperationException($"Entra ID source '{source.Name}' needs tenant_id and client_id.");
        }

        // The connection reference holds the app registration's client secret.
        return EntraIdPreset.Create(settings, ConnectionString(source), RestClient);
    }

    public static RestSourceSettings ReadRestSettings(string settingsJson) =>
        JsonSerializer.Deserialize<RestSourceSettings>(settingsJson, JsonOptions)
            ?? throw new InvalidOperationException("REST source settings are missing.");

    private RestConnector CreateRest(SourceSystem source)
    {
        var settings = ReadRestSettings(source.Settings);
        if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var baseUrl) || settings.Objects is not { Count: > 0 })
        {
            throw new InvalidOperationException($"REST source '{source.Name}' needs base_url and at least one object.");
        }

        // The token is optional (some internal APIs need none); when a connection reference is set it must resolve.
        var token = string.IsNullOrWhiteSpace(source.ConnectionRef) ? null : ConnectionString(source);
        var objects = settings.Objects.Select(o => new RestObject(o.Name, o.Path, o.ItemsPath ?? string.Empty, o.Key, o.NextLinkPath, o.ForEach, o.ParentFields)).ToList();
        return new RestConnector(new RestConnectorOptions(baseUrl, objects, token, settings.MaxPages, settings.AllowHttp), RestClient);
    }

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

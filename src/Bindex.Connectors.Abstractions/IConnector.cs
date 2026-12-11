namespace Bindex.Connectors;

/// <summary>
/// A read-only connection to one customer data source. Every source type
/// (SQL Server, PostgreSQL, CSV, APIs) implements this same contract.
/// </summary>
public interface IConnector
{
    /// <summary>Short identifier of the source type, for example "sqlserver".</summary>
    string Kind { get; }

    /// <summary>Checks that the source is reachable with the configured read-only account.</summary>
    Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken);

    /// <summary>Reads the source catalog: objects, columns, keys and row counts.</summary>
    Task<SourceSchema> DiscoverSchemaAsync(CancellationToken cancellationToken);

    /// <summary>Streams every row of one source object, page by page, ordered by its key.</summary>
    IAsyncEnumerable<SourceRow> ExtractSnapshotAsync(
        SourceObjectRef source,
        ExtractOptions options,
        CancellationToken cancellationToken);
}

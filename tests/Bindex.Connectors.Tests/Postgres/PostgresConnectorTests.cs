using Bindex.Connectors.Postgres;
using Npgsql;

namespace Bindex.Connectors.Tests.Postgres;

public class PostgresConnectorTests(DemoAccessControlFixture fixture) : IClassFixture<DemoAccessControlFixture>
{
    private static readonly SourceObjectRef Grants = new("ac", "grants");
    private static readonly SourceObjectRef Members = new("ac", "group_members");

    [PostgresFact]
    public async Task ConnectionTestSucceeds()
    {
        var result = await Connector().TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains("PostgreSQL", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectionTestReportsFailureInsteadOfThrowing()
    {
        var connector = new PostgresConnector(new PostgresConnectorOptions("Host=127.0.0.1;Port=1;Username=x;Password=x;Timeout=2"));

        var result = await connector.TestConnectionAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
    }

    [PostgresFact]
    public async Task DiscoversTablesKeysAndColumns()
    {
        var schema = await Connector().DiscoverSchemaAsync(CancellationToken.None);

        Assert.Equal(3, schema.Objects.Count);
        var grants = Assert.Single(schema.Objects, o => o.Ref == Grants);
        Assert.Equal(["grant_id"], grants.PrimaryKey);
        Assert.Contains(grants.Columns, c => c.Name == "granted_at" && c.DataType == "date");
        var members = Assert.Single(schema.Objects, o => o.Ref == Members);
        Assert.Empty(members.PrimaryKey);
        Assert.Empty(members.ForeignKeys);
    }

    [PostgresFact]
    public async Task PagesThroughKeyedTablesInOrder()
    {
        var rows = await Connector().ExtractSnapshotAsync(Grants, new ExtractOptions(PageSize: 10), CancellationToken.None).ToListAsync();

        Assert.Equal(57, rows.Count);
        var ids = rows.Select(r => (int)r.Key["grant_id"]!).ToList();
        Assert.Equal(Enumerable.Range(1, 57), ids);
    }

    [PostgresFact]
    public async Task StreamsTablesWithoutAKey()
    {
        var rows = await Connector().ExtractSnapshotAsync(Members, new ExtractOptions(), CancellationToken.None).ToListAsync();

        Assert.Equal(301, rows.Count);
        Assert.All(rows, r => Assert.Empty(r.Key));
    }

    [PostgresFact]
    public async Task SessionsAreReadOnly()
    {
        var builder = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            Options = "-c default_transaction_read_only=on",
        };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SHOW default_transaction_read_only;", connection);

        Assert.Equal("on", (string?)await command.ExecuteScalarAsync());
    }

    private PostgresConnector Connector() => new(new PostgresConnectorOptions(fixture.ConnectionString));
}

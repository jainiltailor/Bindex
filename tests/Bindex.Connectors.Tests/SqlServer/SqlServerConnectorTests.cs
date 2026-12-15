using Bindex.Connectors.SqlServer;

namespace Bindex.Connectors.Tests.SqlServer;

public class SqlServerConnectorTests(DemoCameraOpsFixture fixture) : IClassFixture<DemoCameraOpsFixture>
{
    private static readonly SourceObjectRef Cameras = new("cam", "Cameras");

    [SqlServerFact]
    public async Task ConnectionTestSucceeds()
    {
        var result = await Connector().TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains("CameraOps", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectionTestReportsFailureInsteadOfThrowing()
    {
        var connector = new SqlServerConnector(new SqlServerConnectorOptions(
            "Server=127.0.0.1,1;User Id=x;Password=x;Connect Timeout=2;TrustServerCertificate=true"));

        var result = await connector.TestConnectionAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [SqlServerFact]
    public async Task DiscoversTablesColumnsKeysAndRowCounts()
    {
        var schema = await Connector().DiscoverSchemaAsync(CancellationToken.None);

        var cameras = Assert.Single(schema.Objects, o => o.Ref == Cameras);
        Assert.Equal(["CameraId"], cameras.PrimaryKey);
        Assert.Equal(507, cameras.RowCount);
        Assert.Contains(cameras.Columns, c => c.Name == "MacAddr" && c.DataType == "nvarchar");
        Assert.Contains(cameras.Columns, c => c.Name == "OperatorEmail" && c.IsNullable);
        Assert.Empty(cameras.ForeignKeys); // the demo estate deliberately has none
        Assert.Contains(schema.Objects, o => o.Ref == new SourceObjectRef("cam", "ModelDeployments"));
    }

    [SqlServerFact]
    public async Task SnapshotPagesThroughEveryRowInKeyOrder()
    {
        var rows = new List<SourceRow>();
        await foreach (var row in Connector().ExtractSnapshotAsync(Cameras, new ExtractOptions(PageSize: 50), CancellationToken.None))
        {
            rows.Add(row);
        }

        Assert.Equal(507, rows.Count);
        var ids = rows.Select(r => (int)r.Key["CameraId"]!).ToList();
        Assert.Equal(ids.Order(), ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Contains(rows, r => r.Values["OperatorEmail"] is null);
    }

    [SqlServerFact]
    public async Task UnknownObjectFailsClearly()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in Connector().ExtractSnapshotAsync(new SourceObjectRef("cam", "Missing"), new ExtractOptions(), CancellationToken.None))
            {
            }
        });

        Assert.Contains("cam.Missing", error.Message, StringComparison.Ordinal);
    }

    private SqlServerConnector Connector() => new(new SqlServerConnectorOptions(fixture.ConnectionString));
}

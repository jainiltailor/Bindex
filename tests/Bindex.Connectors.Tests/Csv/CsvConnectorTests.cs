using Bindex.Connectors.Csv;

namespace Bindex.Connectors.Tests.Csv;

public class CsvConnectorTests
{
    private static readonly string HrExport = TestData.PathOf("hr_export.csv");

    [Fact]
    public async Task DiscoversColumnsTypesAndRowCount()
    {
        var connector = new CsvConnector(new CsvConnectorOptions(HrExport, ["employee_id"]));

        var schema = await connector.DiscoverSchemaAsync(CancellationToken.None);

        var table = Assert.Single(schema.Objects);
        Assert.Equal(new SourceObjectRef(null, "hr_export"), table.Ref);
        Assert.Equal(200, table.RowCount);
        Assert.Equal(10, table.Columns.Count);
        Assert.Equal(["employee_id"], table.PrimaryKey);
        Assert.Equal("date", table.Columns.Single(c => c.Name == "start_date").DataType);
        Assert.True(table.Columns.Single(c => c.Name == "leave_date").IsNullable);
        Assert.False(table.Columns.Single(c => c.Name == "work_email").IsNullable);
    }

    [Fact]
    public async Task ExtractsEveryRowKeyedByTheConfiguredColumn()
    {
        var connector = new CsvConnector(new CsvConnectorOptions(HrExport, ["employee_id"]));

        var rows = await connector.ExtractSnapshotAsync(connector.ObjectRef, new ExtractOptions(), CancellationToken.None).ToListAsync();

        Assert.Equal(200, rows.Count);
        Assert.Equal("E1001", rows[0].Key["employee_id"]);
        Assert.Contains(rows, r => r.Values["leave_date"] is null);
        Assert.Contains(rows, r => ((string)r.Values["ad_login"]!).StartsWith("CORP\\", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FallsBackToRowNumbersWithoutAKey()
    {
        var connector = new CsvConnector(new CsvConnectorOptions(HrExport));

        var rows = await connector.ExtractSnapshotAsync(connector.ObjectRef, new ExtractOptions(), CancellationToken.None).ToListAsync();

        Assert.Equal(1L, rows[0].Key[CsvConnectorOptions.RowNumberColumn]);
        Assert.Equal(200L, rows[^1].Key[CsvConnectorOptions.RowNumberColumn]);
    }

    [Fact]
    public async Task UnknownKeyColumnFailsClearly()
    {
        var connector = new CsvConnector(new CsvConnectorOptions(HrExport, ["nope"]));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            connector.ExtractSnapshotAsync(connector.ObjectRef, new ExtractOptions(), CancellationToken.None).ToListAsync());

        Assert.Contains("nope", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingFileReportsFailure()
    {
        var connector = new CsvConnector(new CsvConnectorOptions(Path.Combine(Path.GetTempPath(), "does-not-exist.csv")));

        var result = await connector.TestConnectionAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
    }

    [Theory]
    [InlineData(new[] { "1", "22", "" }, "integer")]
    [InlineData(new[] { "1.5", "2" }, "decimal")]
    [InlineData(new[] { "2026-01-05", "" }, "date")]
    [InlineData(new[] { "true", "False" }, "boolean")]
    [InlineData(new[] { "a", "1" }, "text")]
    [InlineData(new[] { "", "" }, "text")]
    public void InfersTypes(string[] values, string expected)
    {
        Assert.Equal(expected, CsvTypes.Infer(values));
    }
}

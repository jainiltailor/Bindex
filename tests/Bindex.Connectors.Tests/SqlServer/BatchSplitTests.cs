namespace Bindex.Connectors.Tests.SqlServer;

public class BatchSplitTests
{
    [Fact]
    public void SplitsOnGoLines()
    {
        var batches = DemoCameraOpsFixture.SplitBatches("USE X;\nGO\nSELECT 1;\nSELECT 2;\nGO\n").ToList();

        Assert.Equal(["USE X;", "SELECT 1;\nSELECT 2;"], batches);
    }

    [Fact]
    public void DemoScriptSplitsIntoManyBatches()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "camera_ops.sqlserver.sql"));

        var batches = DemoCameraOpsFixture.SplitBatches(script).ToList();

        Assert.True(batches.Count > 10);
        Assert.DoesNotContain(batches, b => b.Contains("\nGO\n", StringComparison.Ordinal));
    }
}

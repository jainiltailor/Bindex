using Microsoft.Data.SqlClient;

namespace Bindex.Connectors.Tests.SqlServer;

/// <summary>Loads the demo camera operations database into the test SQL Server once per test class.</summary>
public sealed class DemoCameraOpsFixture : IAsyncLifetime
{
    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        var server = Environment.GetEnvironmentVariable(SqlServerFactAttribute.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(server))
        {
            return;
        }

        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "camera_ops.sqlserver.sql"));
        await using (var connection = new SqlConnection(server))
        {
            await connection.OpenAsync();
            foreach (var batch in SplitBatches(script))
            {
                await using var command = new SqlCommand(batch, connection) { CommandTimeout = 120 };
                await command.ExecuteNonQueryAsync();
            }
        }

        ConnectionString = new SqlConnectionStringBuilder(server) { InitialCatalog = "CameraOps" }.ConnectionString;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Splits a script on lines that contain only GO, as sqlcmd does.</summary>
    public static IEnumerable<string> SplitBatches(string script) =>
        script.ReplaceLineEndings("\n")
            .Split("\nGO\n")
            .Select(b => b.Trim())
            .Where(b => b.Length > 0 && b != "GO");
}

using Npgsql;

namespace Bindex.Connectors.Tests.Postgres;

/// <summary>Loads the demo access control database into a throwaway PostgreSQL database.</summary>
public sealed class DemoAccessControlFixture : IAsyncLifetime
{
    private string? _admin;
    private readonly string _name = $"bindex_ac_{Guid.NewGuid():N}";

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        _admin = Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(_admin))
        {
            return;
        }

        await Execute(_admin, $"CREATE DATABASE \"{_name}\"");
        ConnectionString = new NpgsqlConnectionStringBuilder(_admin) { Database = _name, Pooling = false }.ConnectionString;
        await Execute(ConnectionString, await File.ReadAllTextAsync(TestData.PathOf("access_control.postgres.sql")));
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_admin))
        {
            await Execute(_admin, $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
        }
    }

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100 // Test setup runs the trusted demo script.
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }
}

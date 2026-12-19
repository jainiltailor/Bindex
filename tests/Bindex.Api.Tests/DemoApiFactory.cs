using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Bindex.Api.Tests;

/// <summary>Hosts the API against a fresh PostgreSQL database, migrated on start-up, with the demo enabled.</summary>
public class DemoApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    /// <summary>Most API tests run with sign-in disabled; <see cref="AuthApiFactory"/> turns it on.</summary>
    protected virtual string AuthMode => "Disabled";

    private readonly string _name = $"bindex_api_{Guid.NewGuid():N}";
    private string? _admin;
    private string _connectionString = string.Empty;

    public async Task InitializeAsync()
    {
        _admin = Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(_admin))
        {
            return;
        }

        await Execute(_admin, $"CREATE DATABASE \"{_name}\"");
        _connectionString = new NpgsqlConnectionStringBuilder(_admin) { Database = _name, Pooling = false }.ConnectionString;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        if (!string.IsNullOrWhiteSpace(_admin))
        {
            await Execute(_admin, $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseSetting("ConnectionStrings:Bindex", _connectionString);
        builder.UseSetting("Bindex:Database:MigrateOnStartup", "true");
        builder.UseSetting("Bindex:Demo:Enabled", "true");
        builder.UseSetting("Bindex:Auth:Mode", AuthMode);
    }

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100 // Test setup with a generated database name.
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }
}

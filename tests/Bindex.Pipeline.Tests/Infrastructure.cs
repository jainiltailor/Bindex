using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bindex.Pipeline.Tests;

/// <summary>A test that needs PostgreSQL; runs when BINDEX_TEST_POSTGRES is set, otherwise skipped.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string EnvironmentVariable = "BINDEX_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable)))
        {
            Skip = $"Set {EnvironmentVariable} to a PostgreSQL connection string to run this test.";
        }
    }
}

/// <summary>A throwaway PostgreSQL database, dropped when disposed.</summary>
public sealed class ScratchDatabase : IAsyncDisposable
{
    private readonly string _admin;
    private readonly string _name;

    private ScratchDatabase(string admin, string name)
    {
        _admin = admin;
        _name = name;
        ConnectionString = new NpgsqlConnectionStringBuilder(admin) { Database = name, Pooling = false }.ConnectionString;
    }

    public string ConnectionString { get; }

    public static async Task<ScratchDatabase> CreateAsync(string prefix)
    {
        var admin = Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable)!;
        var database = new ScratchDatabase(admin, $"{prefix}_{Guid.NewGuid():N}");
        await database.ExecuteOnAdminAsync($"CREATE DATABASE \"{database._name}\"");
        return database;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100 // Trusted test SQL.
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }

    public Bindex.Data.BindexDbContext CreateStoreContext()
    {
        var builder = new DbContextOptionsBuilder<Bindex.Data.BindexDbContext>();
        Bindex.Data.DataServiceCollectionExtensions.UseBindexPostgres(builder, ConnectionString);
        return new Bindex.Data.BindexDbContext(builder.Options);
    }

    public async ValueTask DisposeAsync() => await ExecuteOnAdminAsync($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");

    private async Task ExecuteOnAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_admin);
        await connection.OpenAsync();
#pragma warning disable CA2100 // Generated database names only.
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>A clock tests can move.</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}

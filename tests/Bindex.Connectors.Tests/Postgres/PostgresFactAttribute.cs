namespace Bindex.Connectors.Tests.Postgres;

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

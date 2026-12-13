namespace Bindex.Data.Tests;

/// <summary>
/// A test that needs a real PostgreSQL server. It runs when the BINDEX_TEST_POSTGRES environment
/// variable holds a connection string (CI sets it); otherwise it is reported as skipped.
/// </summary>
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

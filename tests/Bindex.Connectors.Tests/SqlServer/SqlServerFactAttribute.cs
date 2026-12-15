namespace Bindex.Connectors.Tests.SqlServer;

/// <summary>
/// A test that needs a real SQL Server. It runs when BINDEX_TEST_SQLSERVER holds a connection string
/// for a login that can create databases (CI sets it); otherwise it is reported as skipped.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SqlServerFactAttribute : FactAttribute
{
    public const string EnvironmentVariable = "BINDEX_TEST_SQLSERVER";

    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable)))
        {
            Skip = $"Set {EnvironmentVariable} to a SQL Server connection string to run this test.";
        }
    }
}

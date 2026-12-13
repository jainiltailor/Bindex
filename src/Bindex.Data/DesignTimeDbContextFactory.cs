using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Bindex.Data;

/// <summary>Used only by the EF Core tools to create migrations.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<BindexDbContext>
{
    public BindexDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("BINDEX_CONNECTION_STRING")
            ?? "Host=localhost;Port=5432;Database=bindex;Username=bindex;Password=change-me";

        var builder = new DbContextOptionsBuilder<BindexDbContext>();
        builder.UseBindexPostgres(connectionString);
        return new BindexDbContext(builder.Options);
    }
}

using Bindex.Data.Queries;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Bindex.Data;

public static class DataServiceCollectionExtensions
{
    /// <summary>Registers the canonical store against the given PostgreSQL connection string.</summary>
    public static IServiceCollection AddBindexData(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<BindexDbContext>(options => options.UseBindexPostgres(connectionString));
        services.AddScoped<GraphStore>();
        services.AddScoped<GraphQueries>();
        services.AddScoped<AccessQueries>();
        services.AddScoped<AuditQueries>();
        services.AddScoped<ProvenanceQueries>();
        services.AddScoped<Sync.AuditLog>();
        services.AddScoped<Export.AuditExporter>();
        services.AddScoped<Sync.SnapshotApplier>();
        services.AddScoped<Sync.ReviewTracker>();
        services.AddScoped<Sync.AuditRetention>();
        services.AddOptions<Sync.AuditRetentionOptions>();
        services.AddScoped<Policies.PolicyEvaluator>();
        services.AddScoped<Reports.ReportBuilder>();
        services.AddOptions<Policies.PolicyOptions>();
        services.AddSingleton(TimeProvider.System);
        return services;
    }

    /// <summary>The one place PostgreSQL options are set, shared by the app, migrations and tests.</summary>
    public static DbContextOptionsBuilder UseBindexPostgres(this DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__migrations"))
            .UseSnakeCaseNamingConvention();
}

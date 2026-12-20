using Microsoft.Extensions.DependencyInjection;

namespace Bindex.Pipeline;

public static class PipelineServiceCollectionExtensions
{
    /// <summary>One shared client for webhook delivery, with a short timeout so a slow receiver cannot hold up syncs.</summary>
    private static readonly HttpClient AlertClient = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Registers the connector factory and the sync runner (requires AddBindexData).</summary>
    public static IServiceCollection AddBindexPipeline(this IServiceCollection services)
    {
        services.AddSingleton<ConnectorFactory>();
        services.AddScoped<SyncRunner>();
        services.AddScoped<LinkDiscovery>();
        services.AddScoped(sp => new PolicyAlerts(
            sp.GetRequiredService<Bindex.Data.Policies.PolicyEvaluator>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Bindex.Data.Policies.PolicyOptions>>(),
            AlertClient,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PolicyAlerts>>()));
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;

namespace Bindex.Pipeline;

public static class PipelineServiceCollectionExtensions
{
    /// <summary>Registers the connector factory and the sync runner (requires AddBindexData).</summary>
    public static IServiceCollection AddBindexPipeline(this IServiceCollection services)
    {
        services.AddSingleton<ConnectorFactory>();
        services.AddScoped<SyncRunner>();
        services.AddScoped<LinkDiscovery>();
        return services;
    }
}

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using pefi.persistence;
using PeFi.Proxy.Application.Abstractions;
using PeFi.Proxy.Infrastructure.Configuration;
using PeFi.Proxy.Infrastructure.Persistence;

namespace PeFi.Proxy.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddPeFiProxyInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddPeFiPersistance(options =>
        {
            options.ConnectionString = configuration.GetValue<string>("MongoDB:ConnectionString") ?? "";
        });
        services.AddSingleton<IRouteRepository, PersistedRouteRepository>();
        services.AddSingleton<IClusterRepository, PersistedClusterRepository>();
        services.AddSingleton<IProxyRuntimeConfiguration, YarpProxyRuntimeConfiguration>();
        services.AddHostedService<ProxyConfig>();
        services.AddSingleton(new SemaphoreSlim(1, 1));
        return services;
    }
}

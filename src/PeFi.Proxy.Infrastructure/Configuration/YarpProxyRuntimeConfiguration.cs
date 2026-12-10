using PeFi.Proxy.Application.Abstractions;
using PeFi.Proxy.Application.Configuration;
using Yarp.ReverseProxy.Configuration;

namespace PeFi.Proxy.Infrastructure.Configuration;

internal sealed class YarpProxyRuntimeConfiguration(
    InMemoryConfigProvider memoryConfigProvider,
    IProxyConfigProvider appSettingsConfigProvider,
    IConfigValidator validator) : IProxyRuntimeConfiguration
{
    public ProxyConfigurationSnapshot GetConfiguration()
    {
        var staticConfig = appSettingsConfigProvider.GetConfig();
        var dynamicConfig = memoryConfigProvider.GetConfig();
        return new ProxyConfigurationSnapshot(
            staticConfig.Routes.Select(ToDefinition).ToArray(),
            dynamicConfig.Routes.Select(ToDefinition).ToArray(),
            staticConfig.Clusters.Select(ToDefinition).ToArray(),
            dynamicConfig.Clusters.Select(ToDefinition).ToArray());
    }

    public async Task<IReadOnlyList<string>> ValidateRouteAsync(RouteDefinition route)
        => (await validator.ValidateRouteAsync(ToRouteConfig(route)))
            .Select(error => error.Message)
            .ToArray();

    public async Task<IReadOnlyList<string>> ValidateClusterAsync(ClusterDefinition cluster)
        => (await validator.ValidateClusterAsync(ToClusterConfig(cluster)))
            .Select(error => error.Message)
            .ToArray();

    public void UpdateDynamicConfiguration(
        IReadOnlyList<RouteDefinition> routes,
        IReadOnlyList<ClusterDefinition> clusters)
        => memoryConfigProvider.Update(
            routes.Select(ToRouteConfig).ToArray(),
            clusters.Select(ToClusterConfig).ToArray());

    private static RouteDefinition ToDefinition(RouteConfig route)
        => new(route.RouteId, route.ClusterId, route.Match is null
            ? null
            : new MatchDefinition(route.Match.Hosts?.ToArray(), route.Match.Path));

    private static ClusterDefinition ToDefinition(ClusterConfig cluster)
        => new(cluster.ClusterId, cluster.Destinations?.ToDictionary(
            pair => pair.Key,
            pair => new DestinationDefinition(pair.Value.Address)));

    private static RouteConfig ToRouteConfig(RouteDefinition route)
        => new()
        {
            RouteId = route.RouteId,
            ClusterId = route.ClusterId!,
            Match = route.Match is null
                ? null!
                : new RouteMatch { Hosts = route.Match.Hosts, Path = route.Match.Path }
        };

    private static ClusterConfig ToClusterConfig(ClusterDefinition cluster)
        => new()
        {
            ClusterId = cluster.ClusterId,
            Destinations = cluster.Destinations?.ToDictionary(
                pair => pair.Key,
                pair => new DestinationConfig { Address = pair.Value.Address! })
        };
}

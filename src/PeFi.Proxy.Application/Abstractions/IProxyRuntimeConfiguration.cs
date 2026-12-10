using PeFi.Proxy.Application.Configuration;

namespace PeFi.Proxy.Application.Abstractions;

public interface IProxyRuntimeConfiguration
{
    ProxyConfigurationSnapshot GetConfiguration();
    Task<IReadOnlyList<string>> ValidateRouteAsync(RouteDefinition route);
    Task<IReadOnlyList<string>> ValidateClusterAsync(ClusterDefinition cluster);
    void UpdateDynamicConfiguration(
        IReadOnlyList<RouteDefinition> routes,
        IReadOnlyList<ClusterDefinition> clusters);
}

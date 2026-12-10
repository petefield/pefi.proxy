namespace PeFi.Proxy.Application.Configuration;

public sealed record RouteDefinition(string RouteId, string? ClusterId, MatchDefinition? Match);

public sealed record MatchDefinition(string[]? Hosts, string? Path);

public sealed record ClusterDefinition(
    string ClusterId,
    Dictionary<string, DestinationDefinition>? Destinations);

public sealed record DestinationDefinition(string? Address);

public sealed record ProxyConfigurationSnapshot(
    IReadOnlyList<RouteDefinition> StaticRoutes,
    IReadOnlyList<RouteDefinition> DynamicRoutes,
    IReadOnlyList<ClusterDefinition> StaticClusters,
    IReadOnlyList<ClusterDefinition> DynamicClusters);

public sealed record CurrentProxyConfiguration(
    RouteDefinition[] Routes,
    ClusterDefinition[] Clusters,
    string[] ReadOnlyRouteIds,
    string[] ReadOnlyClusterIds);

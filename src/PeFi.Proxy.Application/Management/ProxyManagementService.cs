using PeFi.Proxy.Application.Abstractions;
using PeFi.Proxy.Application.Configuration;
using PeFi.Proxy.Domain.Models;

namespace PeFi.Proxy.Application.Management;

public sealed class ProxyManagementService(
    IRouteRepository routeRepository,
    IClusterRepository clusterRepository,
    IProxyRuntimeConfiguration runtimeConfiguration,
    SemaphoreSlim configurationLock)
{
    public CurrentProxyConfiguration GetCurrentConfiguration()
    {
        var configuration = runtimeConfiguration.GetConfiguration();
        return new CurrentProxyConfiguration(
            configuration.StaticRoutes.Concat(configuration.DynamicRoutes).ToArray(),
            configuration.StaticClusters.Concat(configuration.DynamicClusters).ToArray(),
            configuration.StaticRoutes.Select(route => route.RouteId).ToArray(),
            configuration.StaticClusters.Select(cluster => cluster.ClusterId).ToArray());
    }

    public Task<IReadOnlyList<Route>> GetRoutesAsync()
        => routeRepository.GetAllAsync();

    public Task<IReadOnlyList<Cluster>> GetClustersAsync()
        => clusterRepository.GetAllAsync();

    public async Task<ManagementResult<Cluster>> CreateClusterAsync(
        string? requestedClusterId,
        Dictionary<string, string>? requestedDestinations,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedClusterId))
            return Failure<Cluster>(ManagementErrorKind.BadRequest, "clusterId is required.");

        if (requestedDestinations is null || requestedDestinations.Count == 0)
            return Failure<Cluster>(ManagementErrorKind.BadRequest, "At least one destination is required.");

        foreach (var (key, address) in requestedDestinations)
        {
            if (string.IsNullOrWhiteSpace(address))
                return Failure<Cluster>(ManagementErrorKind.BadRequest, $"Destination '{key}' has an empty address.");
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return Failure<Cluster>(ManagementErrorKind.BadRequest, $"Destination '{key}' must be an absolute http/https URL.");
        }

        await configurationLock.WaitAsync(cancellationToken);
        try
        {
            var clusterId = requestedClusterId.Trim();
            var configuration = runtimeConfiguration.GetConfiguration();

            if (configuration.StaticClusters.Concat(configuration.DynamicClusters)
                .Any(cluster => string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
                return Failure<Cluster>(ManagementErrorKind.Conflict, $"A cluster with id '{clusterId}' already exists.");

            var destinations = requestedDestinations
                .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value.Trim().TrimEnd('/'));
            var cluster = new Cluster(clusterId, clusterId, destinations);
            await clusterRepository.AddAsync(cluster);

            var clusters = configuration.DynamicClusters.ToList();
            clusters.Add(ToDefinition(cluster));
            runtimeConfiguration.UpdateDynamicConfiguration(configuration.DynamicRoutes, clusters);

            return ManagementResult<Cluster>.Success(cluster);
        }
        finally
        {
            configurationLock.Release();
        }
    }

    public async Task<ManagementResult<CreateRouteResult>> CreateRouteAsync(
        string? requestedRouteId,
        string? requestedClusterId,
        string? requestedHost,
        string? requestedPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedRouteId))
            return Failure<CreateRouteResult>(ManagementErrorKind.BadRequest, "routeId is required.");
        if (string.IsNullOrWhiteSpace(requestedHost))
            return Failure<CreateRouteResult>(ManagementErrorKind.BadRequest, "host is required.");
        if (string.IsNullOrWhiteSpace(requestedClusterId))
            return Failure<CreateRouteResult>(ManagementErrorKind.BadRequest, "clusterId is required.");

        await configurationLock.WaitAsync(cancellationToken);
        try
        {
            var routeId = requestedRouteId.Trim();
            var clusterId = requestedClusterId.Trim();
            var host = requestedHost.Trim();
            var path = string.IsNullOrWhiteSpace(requestedPath) ? null : requestedPath.Trim();
            var configuration = runtimeConfiguration.GetConfiguration();

            if (configuration.StaticRoutes.Concat(configuration.DynamicRoutes)
                .Any(route => string.Equals(route.RouteId, routeId, StringComparison.OrdinalIgnoreCase)))
                return Failure<CreateRouteResult>(ManagementErrorKind.Conflict, $"A route with id '{routeId}' already exists.");

            if (!configuration.StaticClusters.Concat(configuration.DynamicClusters)
                .Any(cluster => string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
                return Failure<CreateRouteResult>(ManagementErrorKind.UnprocessableEntity, $"Cluster '{clusterId}' does not exist. Create it first.");

            var route = new Route(routeId, routeId, clusterId, host, "", path);
            await routeRepository.AddAsync(route);

            var routes = configuration.DynamicRoutes.ToList();
            routes.Add(ToDefinition(route));
            runtimeConfiguration.UpdateDynamicConfiguration(routes, configuration.DynamicClusters);

            return ManagementResult<CreateRouteResult>.Success(
                new CreateRouteResult(routeId, clusterId, host, path));
        }
        finally
        {
            configurationLock.Release();
        }
    }

    public async Task<ManagementResult<Route>> UpdateRouteAsync(
        string routeId,
        string? requestedClusterId,
        string? requestedHost,
        string? requestedPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedHost))
            return Failure<Route>(ManagementErrorKind.BadRequest, "host is required.");
        if (string.IsNullOrWhiteSpace(requestedClusterId))
            return Failure<Route>(ManagementErrorKind.BadRequest, "clusterId is required.");

        var host = requestedHost.Trim();
        var hostToValidate = host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
        if (host != "*" && (!Uri.TryCreate($"http://{hostToValidate}/", UriKind.Absolute, out var hostUri)
            || Uri.CheckHostName(hostUri.Host) == UriHostNameType.Unknown
            || hostUri.AbsolutePath != "/" || hostUri.UserInfo.Length != 0
            || hostUri.Query.Length != 0 || hostUri.Fragment.Length != 0))
            return Failure<Route>(ManagementErrorKind.BadRequest, "host must be a valid hostname, optionally with a port or wildcard prefix.");

        var path = string.IsNullOrWhiteSpace(requestedPath) ? null : requestedPath.Trim();

        await configurationLock.WaitAsync(cancellationToken);
        try
        {
            var configuration = runtimeConfiguration.GetConfiguration();
            if (configuration.StaticRoutes.Any(route => string.Equals(route.RouteId, routeId, StringComparison.OrdinalIgnoreCase)))
                return Failure<Route>(ManagementErrorKind.Conflict, "Configuration-defined routes cannot be edited here.");

            var existing = (await routeRepository.GetAllAsync())
                .FirstOrDefault(route => string.Equals(route.RouteId, routeId, StringComparison.OrdinalIgnoreCase));
            if (existing is null || !configuration.DynamicRoutes.Any(route =>
                string.Equals(route.RouteId, routeId, StringComparison.OrdinalIgnoreCase)))
                return Failure<Route>(ManagementErrorKind.NotFound, "Route not found.");

            var clusterId = requestedClusterId.Trim();
            if (!configuration.StaticClusters.Concat(configuration.DynamicClusters)
                .Any(cluster => string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
                return Failure<Route>(ManagementErrorKind.UnprocessableEntity, $"Cluster '{clusterId}' does not exist.");

            var replacement = existing with { ClusterId = clusterId, Host = host, Path = path };
            var route = ToDefinition(replacement);
            var errors = await runtimeConfiguration.ValidateRouteAsync(route);
            if (errors.Count > 0)
                return Failure<Route>(ManagementErrorKind.BadRequest, string.Join(" ", errors));

            var updated = await routeRepository.UpdateAsync(existing.Id, replacement);
            if (updated is null)
                return Failure<Route>(ManagementErrorKind.NotFound, "Route no longer exists.");

            var routes = configuration.DynamicRoutes
                .Select(current => string.Equals(current.RouteId, routeId, StringComparison.OrdinalIgnoreCase) ? route : current)
                .ToArray();
            runtimeConfiguration.UpdateDynamicConfiguration(routes, configuration.DynamicClusters);
            return ManagementResult<Route>.Success(replacement);
        }
        finally
        {
            configurationLock.Release();
        }
    }

    public async Task<ManagementResult<bool>> DeleteRouteAsync(
        string routeId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(routeId))
            return Failure<bool>(ManagementErrorKind.BadRequest, "routeId is required.");

        await configurationLock.WaitAsync(cancellationToken);
        try
        {
            var configuration = runtimeConfiguration.GetConfiguration();
            if (configuration.StaticRoutes.Any(route =>
                string.Equals(route.RouteId, routeId, StringComparison.OrdinalIgnoreCase)))
                return Failure<bool>(ManagementErrorKind.Conflict, "Configuration-defined routes cannot be deleted here.");

            var existing = (await routeRepository.GetAllAsync())
                .FirstOrDefault(route => string.Equals(route.RouteId, routeId, StringComparison.OrdinalIgnoreCase));
            if (existing is null || !configuration.DynamicRoutes.Any(route =>
                string.Equals(route.RouteId, routeId, StringComparison.OrdinalIgnoreCase)))
                return Failure<bool>(ManagementErrorKind.NotFound, "Route not found.");

            if (routeRepository is not IRouteDeletionRepository deletionRepository)
                return Failure<bool>(ManagementErrorKind.Conflict, "The route repository does not support deletion.");

            await deletionRepository.DeleteAsync(existing.Id);

            var routes = configuration.DynamicRoutes
                .Where(route => !string.Equals(route.RouteId, routeId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            runtimeConfiguration.UpdateDynamicConfiguration(routes, configuration.DynamicClusters);
            return ManagementResult<bool>.Success(true);
        }
        finally
        {
            configurationLock.Release();
        }
    }

    public async Task<ManagementResult<Cluster>> UpdateClusterAsync(
        string clusterId,
        Dictionary<string, string>? requestedDestinations,
        CancellationToken cancellationToken)
    {
        if (requestedDestinations is null || requestedDestinations.Count == 0)
            return Failure<Cluster>(ManagementErrorKind.BadRequest, "At least one destination is required.");

        var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, address) in requestedDestinations)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(address))
                return Failure<Cluster>(ManagementErrorKind.BadRequest, "Destination names and addresses are required.");
            if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return Failure<Cluster>(ManagementErrorKind.BadRequest, $"Destination '{key}' must be an absolute http/https URL.");
            if (!destinations.TryAdd(key.Trim(), address.Trim().TrimEnd('/')))
                return Failure<Cluster>(ManagementErrorKind.BadRequest, $"Duplicate destination name '{key.Trim()}'.");
        }

        await configurationLock.WaitAsync(cancellationToken);
        try
        {
            var configuration = runtimeConfiguration.GetConfiguration();
            if (configuration.StaticClusters.Any(cluster => string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
                return Failure<Cluster>(ManagementErrorKind.Conflict, "Configuration-defined clusters cannot be edited here.");

            var existing = (await clusterRepository.GetAllAsync())
                .FirstOrDefault(cluster => string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));
            if (existing is null || !configuration.DynamicClusters.Any(cluster =>
                string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
                return Failure<Cluster>(ManagementErrorKind.NotFound, "Cluster not found.");

            var replacement = existing with { Destinations = destinations };
            var cluster = ToDefinition(replacement);
            var errors = await runtimeConfiguration.ValidateClusterAsync(cluster);
            if (errors.Count > 0)
                return Failure<Cluster>(ManagementErrorKind.BadRequest, string.Join(" ", errors));

            var updated = await clusterRepository.UpdateAsync(existing.Id, replacement);
            if (updated is null)
                return Failure<Cluster>(ManagementErrorKind.NotFound, "Cluster no longer exists.");

            var clusters = configuration.DynamicClusters
                .Select(current => string.Equals(current.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase) ? cluster : current)
                .ToArray();
            runtimeConfiguration.UpdateDynamicConfiguration(configuration.DynamicRoutes, clusters);
            return ManagementResult<Cluster>.Success(replacement);
        }
        finally
        {
            configurationLock.Release();
        }
    }

    public async Task<ManagementResult<bool>> DeleteClusterAsync(
        string clusterId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clusterId))
            return Failure<bool>(ManagementErrorKind.BadRequest, "clusterId is required.");

        await configurationLock.WaitAsync(cancellationToken);
        try
        {
            var configuration = runtimeConfiguration.GetConfiguration();
            if (configuration.StaticClusters.Any(cluster =>
                string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
                return Failure<bool>(ManagementErrorKind.Conflict, "Configuration-defined clusters cannot be deleted here.");

            var existing = (await clusterRepository.GetAllAsync())
                .FirstOrDefault(cluster => string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));
            if (existing is null || !configuration.DynamicClusters.Any(cluster =>
                string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
                return Failure<bool>(ManagementErrorKind.NotFound, "Cluster not found.");

            var dependentRoutes = configuration.StaticRoutes
                .Concat(configuration.DynamicRoutes)
                .Where(route => string.Equals(route.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase))
                .Select(route => route.RouteId)
                .ToArray();
            if (dependentRoutes.Length > 0)
                return Failure<bool>(
                    ManagementErrorKind.Conflict,
                    $"Cluster '{clusterId}' is used by route(s): {string.Join(", ", dependentRoutes)}. Remove or reassign those routes first.");

            if (clusterRepository is not IClusterDeletionRepository deletionRepository)
                return Failure<bool>(ManagementErrorKind.Conflict, "The cluster repository does not support deletion.");

            await deletionRepository.DeleteAsync(existing.Id);

            var clusters = configuration.DynamicClusters
                .Where(cluster => !string.Equals(cluster.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            runtimeConfiguration.UpdateDynamicConfiguration(configuration.DynamicRoutes, clusters);
            return ManagementResult<bool>.Success(true);
        }
        finally
        {
            configurationLock.Release();
        }
    }

    private static RouteDefinition ToDefinition(Route route)
        => new(route.RouteId, route.ClusterId, new MatchDefinition([route.Host], route.Path));

    private static ClusterDefinition ToDefinition(Cluster cluster)
        => new(cluster.ClusterId, cluster.Destinations.ToDictionary(
            pair => pair.Key,
            pair => new DestinationDefinition(pair.Value),
            StringComparer.OrdinalIgnoreCase));

    private static ManagementResult<T> Failure<T>(ManagementErrorKind kind, string message)
        => ManagementResult<T>.Failure(kind, message);
}

public sealed record CreateRouteResult(string RouteId, string ClusterId, string Host, string? Path);

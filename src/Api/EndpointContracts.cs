public record CreateClusterRequest(string? ClusterId, Dictionary<string, string>? Destinations);

public record CreateRouteRequest(string? RouteId, string? ClusterId, string? Host, string? Path);

public record CreateRouteResponse(string RouteId, string ClusterId, string Host, string? Path);

/// <summary>Fields to replace on a database-backed route.</summary>
public sealed record UpdateRouteRequest(string? ClusterId, string? Host, string? Path);

/// <summary>Destinations to replace on a database-backed cluster.</summary>
public sealed record UpdateClusterRequest(Dictionary<string, string>? Destinations);

public sealed record DashboardLoginRequest(string? Username, string? Password);

public sealed record DashboardCredentials(string Username, string PasswordHash);

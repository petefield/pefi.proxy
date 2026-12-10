namespace PeFi.Proxy.Domain.Models;

public sealed record Route(
    string Id,
    string RouteId,
    string ClusterId,
    string Host,
    string DestinationAddress,
    string? Path);

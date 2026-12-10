namespace PeFi.Proxy.Domain.Models;

public sealed record Cluster(
    string Id,
    string ClusterId,
    Dictionary<string, string> Destinations);

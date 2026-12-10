using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class GetClustersEndpoint
{
    public static IEndpointRouteBuilder MapGetClustersEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/clusters", async (ProxyManagementService management) =>
                Results.Ok(await management.GetClustersAsync()))
            .WithName("Get Clusters")
        .WithSummary("Get database-backed clusters")
            .RequireAuthorization();
        return endpoints;
    }
}

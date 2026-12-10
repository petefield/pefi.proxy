using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class UpdateClusterEndpoint
{
    public static IEndpointRouteBuilder MapUpdateClusterEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPut("/clusters/{clusterId}", async (
                string clusterId,
                global::UpdateClusterRequest request,
                ProxyManagementService management,
                CancellationToken cancellationToken) =>
            {
                var result = await management.UpdateClusterAsync(
                    clusterId,
                    request.Destinations,
                    cancellationToken);
                return result.ToHttpResult(Results.Ok);
            })
            .WithName("Update Cluster")
            .WithSummary("Update a database-backed cluster")
            .WithOpenApi()
            .RequireAuthorization();
        return endpoints;
    }
}

using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class CreateClusterEndpoint
{
    public static IEndpointRouteBuilder MapCreateClusterEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/clusters", async (
                global::CreateClusterRequest request,
                ProxyManagementService management,
                CancellationToken cancellationToken) =>
            {
                var result = await management.CreateClusterAsync(
                    request.ClusterId,
                    request.Destinations,
                    cancellationToken);
                return result.ToHttpResult(cluster => Results.Created($"/clusters/{cluster.ClusterId}", cluster));
            })
            .WithName("Create Cluster")
            .WithSummary("Create a proxy cluster")
            .RequireAuthorization();
        return endpoints;
    }
}

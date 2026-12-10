using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class DeleteClusterEndpoint
{
    public static IEndpointRouteBuilder MapDeleteClusterEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapDelete("/clusters/{clusterId}", async (
                string clusterId,
                ProxyManagementService management,
                CancellationToken cancellationToken) =>
            {
                var result = await management.DeleteClusterAsync(clusterId, cancellationToken);
                return result.ToHttpResult(_ => TypedResults.NoContent());
            })
            .WithName("Delete Cluster")
            .WithSummary("Delete an unused database-backed cluster")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .RequireAuthorization();
        return endpoints;
    }
}

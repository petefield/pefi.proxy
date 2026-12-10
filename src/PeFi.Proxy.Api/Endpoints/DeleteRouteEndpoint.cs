using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class DeleteRouteEndpoint
{
    public static IEndpointRouteBuilder MapDeleteRouteEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapDelete("/routes/{routeId}", async (
                string routeId,
                ProxyManagementService management,
                CancellationToken cancellationToken) =>
            {
                var result = await management.DeleteRouteAsync(routeId, cancellationToken);
                return result.ToHttpResult(_ => TypedResults.NoContent());
            })
            .WithName("Delete Route")
            .WithSummary("Delete a database-backed route")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .RequireAuthorization();
        return endpoints;
    }
}

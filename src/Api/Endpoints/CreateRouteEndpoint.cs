using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class CreateRouteEndpoint
{
    public static IEndpointRouteBuilder MapCreateRouteEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/routes", async (
                global::CreateRouteRequest request,
                ProxyManagementService management,
                CancellationToken cancellationToken) =>
            {
                var result = await management.CreateRouteAsync(
                    request.RouteId,
                    request.ClusterId,
                    request.Host,
                    request.Path,
                    cancellationToken);
                return result.ToHttpResult(route => Results.Created(
                    $"/routes/{route.RouteId}",
                    new global::CreateRouteResponse(route.RouteId, route.ClusterId, route.Host, route.Path)));
            })
            .WithName("Create Route")
            .WithSummary("Create a proxy route")
            .RequireAuthorization();
        return endpoints;
    }
}

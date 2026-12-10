using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class UpdateRouteEndpoint
{
    public static IEndpointRouteBuilder MapUpdateRouteEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPut("/routes/{routeId}", async (
                string routeId,
                global::UpdateRouteRequest request,
                ProxyManagementService management,
                CancellationToken cancellationToken) =>
            {
                var result = await management.UpdateRouteAsync(
                    routeId,
                    request.ClusterId,
                    request.Host,
                    request.Path,
                    cancellationToken);
                return result.ToHttpResult(Results.Ok);
            })
            .WithName("Update Route")
            .WithSummary("Update a database-backed route")
            .WithOpenApi()
            .RequireAuthorization();
        return endpoints;
    }
}

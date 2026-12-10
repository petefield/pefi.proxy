using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class GetRoutesEndpoint
{
    public static IEndpointRouteBuilder MapGetRoutesEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/routes", async (ProxyManagementService management) =>
                Results.Ok(await management.GetRoutesAsync()))
            .WithName("Get Routes")
        .WithSummary("Get database-backed routes")
            .RequireAuthorization();
        return endpoints;
    }
}

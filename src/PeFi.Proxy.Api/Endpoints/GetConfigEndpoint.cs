using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class GetConfigEndpoint
{
    public static IEndpointRouteBuilder MapGetConfigEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/config", (ProxyManagementService management) =>
                Results.Ok(management.GetCurrentConfiguration()))
            .WithName("Get Current Config")
        .WithSummary("Get the merged static and database-backed proxy configuration")
            .RequireAuthorization();
        return endpoints;
    }
}

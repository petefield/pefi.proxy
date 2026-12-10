namespace PeFi.Proxy.Api.Endpoints;

internal static class DashboardRootEndpoint
{
    public static IEndpointRouteBuilder MapDashboardRootEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapFallbackToFile("/dashboard", "dashboard/index.html");
        return endpoints;
    }
}

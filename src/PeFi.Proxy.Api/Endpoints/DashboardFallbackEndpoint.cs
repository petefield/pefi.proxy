namespace PeFi.Proxy.Api.Endpoints;

internal static class DashboardFallbackEndpoint
{
    public static IEndpointRouteBuilder MapDashboardFallbackEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapFallbackToFile("/dashboard/{**path:nonfile}", "dashboard/index.html");
        return endpoints;
    }
}

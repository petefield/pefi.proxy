using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace PeFi.Proxy.Api.Endpoints;

internal static class DashboardLogoutEndpoint
{
    public static IEndpointRouteBuilder MapDashboardLogoutEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/auth/logout", async (HttpContext context) =>
            {
                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.NoContent();
            })
            .RequireAuthorization()
            .WithName("Dashboard Logout");
        return endpoints;
    }
}

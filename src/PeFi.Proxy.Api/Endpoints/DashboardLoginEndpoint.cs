using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;

namespace PeFi.Proxy.Api.Endpoints;

internal static class DashboardLoginEndpoint
{
    public static IEndpointRouteBuilder MapDashboardLoginEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/auth/login", async (
                global::DashboardLoginRequest request,
                global::DashboardCredentials credentials,
                HttpContext context,
                IPasswordHasher<string> hasher) =>
            {
                var passwordIsValid = hasher.VerifyHashedPassword(
                    credentials.Username,
                    credentials.PasswordHash,
                    request.Password ?? "") != PasswordVerificationResult.Failed;
                if (!string.Equals(request.Username, credentials.Username, StringComparison.Ordinal) || !passwordIsValid)
                    return Results.Unauthorized();

                var identity = new ClaimsIdentity(
                    [new Claim(ClaimTypes.Name, credentials.Username)],
                    CookieAuthenticationDefaults.AuthenticationScheme);
                await context.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    new ClaimsPrincipal(identity),
                    new AuthenticationProperties { IsPersistent = true });
                return Results.NoContent();
            })
            .AllowAnonymous()
            .RequireRateLimiting("dashboard-login")
            .WithName("Dashboard Login");
        return endpoints;
    }
}

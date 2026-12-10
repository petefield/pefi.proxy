using Microsoft.AspNetCore.Antiforgery;

namespace PeFi.Proxy.Api.Endpoints;

internal static class GetAntiforgeryTokenEndpoint
{
    public static IEndpointRouteBuilder MapGetAntiforgeryTokenEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/auth/csrf", (HttpContext context, IAntiforgery antiforgery) =>
            {
                var tokens = antiforgery.GetAndStoreTokens(context);
                return Results.Ok(new { requestToken = tokens.RequestToken });
            })
            .RequireAuthorization()
            .WithName("Get Dashboard Antiforgery Token");
        return endpoints;
    }
}

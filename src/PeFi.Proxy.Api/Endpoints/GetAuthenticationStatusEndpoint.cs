namespace PeFi.Proxy.Api.Endpoints;

internal static class GetAuthenticationStatusEndpoint
{
    public static IEndpointRouteBuilder MapGetAuthenticationStatusEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/auth/status", (HttpContext context) => Results.Ok(new
            {
                authenticated = context.User.Identity?.IsAuthenticated == true,
                username = context.User.Identity?.Name
            }))
            .AllowAnonymous()
            .WithName("Get Dashboard Authentication Status");
        return endpoints;
    }
}

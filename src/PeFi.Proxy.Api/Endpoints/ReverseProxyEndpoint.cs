using System.Diagnostics;
using System.Diagnostics.Metrics;
using Yarp.ReverseProxy.Model;

namespace PeFi.Proxy.Api.Endpoints;

internal static class ReverseProxyEndpoint
{
    public static IEndpointRouteBuilder MapReverseProxyEndpoint(
        this IEndpointRouteBuilder endpoints,
        Counter<long> requestCounter,
        Histogram<double> requestDuration)
    {
        endpoints.MapReverseProxy(pipeline =>
        {
            pipeline.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue("Cookie", out var cookieHeaders))
                {
                    context.Request.Headers.Cookie = string.Join("; ",
                        cookieHeaders
                            .SelectMany(header => header?.Split(';') ?? [])
                            .Select(cookie => cookie.Trim())
                            .Where(cookie =>
                            {
                                var separator = cookie.IndexOf('=');
                                var name = separator < 0 ? cookie : cookie[..separator].Trim();
                                return !string.Equals(name, DashboardCookieNames.Authentication, StringComparison.OrdinalIgnoreCase)
                                    && !string.Equals(name, DashboardCookieNames.Antiforgery, StringComparison.OrdinalIgnoreCase);
                            }));
                }

                await next();
            });

            pipeline.Use(async (context, next) =>
            {
                var start = DateTime.UtcNow;
                await next();
                var elapsed = (DateTime.UtcNow - start).TotalSeconds;
                var feature = context.Features.Get<IReverseProxyFeature>();
                var routeId = feature?.Route?.Config?.RouteId ?? "unknown";
                var method = context.Request.Method;
                var status = context.Response.StatusCode.ToString();
                Activity.Current?.SetTag("proxy.route", routeId);
                requestCounter.Add(1,
                    new KeyValuePair<string, object?>("route", routeId),
                    new KeyValuePair<string, object?>("method", method),
                    new KeyValuePair<string, object?>("status_code", status));
                requestDuration.Record(elapsed,
                    new KeyValuePair<string, object?>("route", routeId),
                    new KeyValuePair<string, object?>("method", method),
                    new KeyValuePair<string, object?>("status_code", status));
            });
        });
        return endpoints;
    }
}

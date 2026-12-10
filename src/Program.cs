using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Serilog;
using Serilog.Enrichers.Span;
using Serilog.Formatting.Compact;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using pefi.persistence;
using PeFi.Proxy;
using PeFi.Proxy.Models;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Model;

const string DashboardAuthenticationCookieName = "pefi.dashboard.auth";
const string DashboardAntiforgeryCookieName = "pefi.dashboard.csrf";

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables();
builder.Configuration.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
builder.Configuration.AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: true);

var cookieSecurePolicy = builder.Environment.IsDevelopment()
    ? CookieSecurePolicy.SameAsRequest
    : CookieSecurePolicy.Always;

builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.WithSpan()
    .WriteTo.Console(new CompactJsonFormatter()));

var tlsCertificateSelector = TlsCertificateSelector.FromDirectory(builder.Configuration.GetSection("Tls"));
var httpPort = builder.Configuration.GetValue<int?>("HTTP_PORT") ?? 8080;
var httpsPort = builder.Configuration.GetValue<int?>("HTTPS_PORT")
    ?? builder.Configuration.GetValue<int?>("Tls:Port")
    ?? 8443;

builder.WebHost.ConfigureKestrel(options =>
{
    // Always accept HTTP
    options.ListenAnyIP(httpPort);

    // Add HTTPS only when certs are configured
    if (tlsCertificateSelector.HasCertificates)
    {
        options.ConfigureHttpsDefaults(httpsOptions =>
        {
            Console.WriteLine("TLS certificates loaded. HTTPS will be enabled.");
            httpsOptions.ServerCertificateSelector = (_, serverName) =>{
                Console.WriteLine($"TLS certificates Select : {serverName}.");
                return tlsCertificateSelector.Select(serverName);
            };
        });

        options.ListenAnyIP(httpsPort, listenOptions => listenOptions.UseHttps());
    }
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<IPasswordHasher<string>, PasswordHasher<string>>();
builder.Services.AddSingleton(serviceProvider =>
{
    var configuration = serviceProvider.GetRequiredService<IConfiguration>();
    var username = configuration["DashboardAuth:Username"];
    var password = configuration["DashboardAuth:Password"];
    if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        throw new InvalidOperationException("DashboardAuth:Username and DashboardAuth:Password must be configured.");

    var hasher = serviceProvider.GetRequiredService<IPasswordHasher<string>>();
    return new DashboardCredentials(username, hasher.HashPassword(username, password));
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = DashboardAuthenticationCookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = cookieSecurePolicy;
        options.Cookie.Path = "/";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = DashboardAntiforgeryCookieName;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
    options.Cookie.Path = "/";
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("dashboard-login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var meter = new Meter("pefi.proxy");
var requestCounter = meter.CreateCounter<long>(
    "pefi_proxy_requests_total",
    description: "Total number of requests proxied, tagged by route, method and status code.");
var requestDuration = meter.CreateHistogram<double>(
    "pefi_proxy_request_duration_seconds",
    unit: "s",
    description: "Duration of proxied requests in seconds.");

builder.Services.AddSingleton(meter);
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("pefi-proxy"))
    .WithMetrics(metrics =>
    {
        metrics.AddAspNetCoreInstrumentation();
        metrics.AddMeter("pefi.proxy");
        metrics.AddView("pefi_proxy_request_duration_seconds",
            new ExplicitBucketHistogramConfiguration
            {
                Boundaries = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1.0, 2.5, 5.0]
            });
        metrics.AddPrometheusExporter();
    })
    .WithTracing(tracing =>
    {
        var otlpEndpoint = builder.Configuration.GetValue<string>("OTEL_EXPORTER_OTLP_ENDPOINT")
            ?? "http://localhost:4317";
        tracing.AddAspNetCoreInstrumentation(o =>
        {
            o.EnrichWithHttpRequest = (activity, request) =>
            {
                activity.SetTag("proxy.host", request.Host.Value);
            };
        });
        tracing.AddHttpClientInstrumentation();
        tracing.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
    });
builder.Services.AddReverseProxy()
    .LoadFromMemory([], [])
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

builder.Services.AddPeFiPersistance(options => {
    options.ConnectionString = builder.Configuration.GetValue<string>("MongoDB:ConnectionString") ?? "";
});

builder.Services.AddHostedService<ProxyConfig>();
builder.Services.AddSingleton(new SemaphoreSlim(1, 1));

var app = builder.Build();
_ = app.Services.GetRequiredService<DashboardCredentials>();
if (tlsCertificateSelector.HasCertificates)
    app.Lifetime.ApplicationStopping.Register(tlsCertificateSelector.Dispose);

app.MapGet("/config", (InMemoryConfigProvider memoryConfigProvider, IProxyConfigProvider appSettingsConfigProvider) => {
    var appSettingsConfig = appSettingsConfigProvider.GetConfig();
    var memoryConfig = memoryConfigProvider.GetConfig();

    return new
    {
        Routes = appSettingsConfig.Routes.Concat(memoryConfig.Routes),
        Clusters = appSettingsConfig.Clusters.Concat(memoryConfig.Clusters),
        ReadOnlyRouteIds = appSettingsConfig.Routes.Select(r => r.RouteId),
        ReadOnlyClusterIds = appSettingsConfig.Clusters.Select(c => c.ClusterId),
    };
}).WithName("Get Current Config")
.WithOpenApi()
.RequireAuthorization();

app.MapGet("/clusters", async (IDataStore dataStore) =>
{
    var clusters = await dataStore.Get<PersistedCluster>("pefi", "clusters");
    return Results.Ok(clusters);
}).WithName("Get Clusters")
.WithOpenApi()
.RequireAuthorization();

app.MapGet("/routes", async (IDataStore dataStore) =>
{
    var routes = await dataStore.Get<PersistedRoute>("pefi", "routes");
    return Results.Ok(routes);
}).WithName("Get Routes")
.WithOpenApi()
.RequireAuthorization();

app.MapGet("/auth/status", (HttpContext context) => Results.Ok(new
{
    authenticated = context.User.Identity?.IsAuthenticated == true,
    username = context.User.Identity?.Name
}))
.AllowAnonymous()
.WithName("Get Dashboard Authentication Status");

app.MapGet("/auth/csrf", (HttpContext context, IAntiforgery antiforgery) =>
{
    var tokens = antiforgery.GetAndStoreTokens(context);
    return Results.Ok(new { requestToken = tokens.RequestToken });
})
.RequireAuthorization()
.WithName("Get Dashboard Antiforgery Token");

app.MapPost("/auth/login", async (DashboardLoginRequest request, DashboardCredentials credentials, HttpContext context, IPasswordHasher<string> hasher) =>
{
    var passwordIsValid = hasher.VerifyHashedPassword(credentials.Username, credentials.PasswordHash, request.Password ?? "")
        != PasswordVerificationResult.Failed;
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

app.MapPost("/auth/logout", async (HttpContext context) =>
{
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.NoContent();
})
.RequireAuthorization()
.WithName("Dashboard Logout");

app.MapPost("/clusters", async (CreateClusterRequest request, InMemoryConfigProvider memoryConfigProvider, IProxyConfigProvider appSettingsConfigProvider, IDataStore dataStore, SemaphoreSlim configLock, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.ClusterId))
        return Results.BadRequest(new { error = "clusterId is required." });

    if (request.Destinations is null || request.Destinations.Count == 0)
        return Results.BadRequest(new { error = "At least one destination is required." });

    foreach (var (key, address) in request.Destinations)
    {
        if (string.IsNullOrWhiteSpace(address))
            return Results.BadRequest(new { error = $"Destination '{key}' has an empty address." });
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return Results.BadRequest(new { error = $"Destination '{key}' must be an absolute http/https URL." });
    }

    await configLock.WaitAsync(cancellationToken);
    try
    {
        var clusterId = request.ClusterId.Trim();

        var appSettingsConfig = appSettingsConfigProvider.GetConfig();
        var memoryConfig = memoryConfigProvider.GetConfig();

        if (appSettingsConfig.Clusters.Any(c => string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase))
            || memoryConfig.Clusters.Any(c => string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
            return Results.Conflict(new { error = $"A cluster with id '{clusterId}' already exists." });

        var destinations = request.Destinations
            .ToDictionary(kvp => kvp.Key.Trim(), kvp => kvp.Value.Trim().TrimEnd('/'));

        var persisted = new PersistedCluster
        {
            Id = clusterId,
            ClusterId = clusterId,
            Destinations = destinations
        };

        await dataStore.Add<PersistedCluster>("pefi", "clusters", persisted);

        var clusters = memoryConfig.Clusters.ToList();
        clusters.Add(persisted.ToClusterConfig());
        var routes = memoryConfig.Routes.ToList();
        memoryConfigProvider.Update(routes, clusters);

        return Results.Created($"/clusters/{clusterId}", persisted);
    }
    finally
    {
        configLock.Release();
    }
})
.WithName("Create Cluster")
.WithOpenApi()
.RequireAuthorization();

app.MapPost("/routes", async (CreateRouteRequest request, InMemoryConfigProvider memoryConfigProvider, IProxyConfigProvider appSettingsConfigProvider, IDataStore dataStore, SemaphoreSlim configLock, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.RouteId))
        return Results.BadRequest(new { error = "routeId is required." });

    if (string.IsNullOrWhiteSpace(request.Host))
        return Results.BadRequest(new { error = "host is required." });

    if (string.IsNullOrWhiteSpace(request.ClusterId))
        return Results.BadRequest(new { error = "clusterId is required." });

    await configLock.WaitAsync(cancellationToken);
    try
    {
        var routeId = request.RouteId.Trim();
        var clusterId = request.ClusterId.Trim();
        var host = request.Host.Trim();
        var path = string.IsNullOrWhiteSpace(request.Path) ? null : request.Path.Trim();

        var appSettingsConfig = appSettingsConfigProvider.GetConfig();
        var memoryConfig = memoryConfigProvider.GetConfig();

        if (appSettingsConfig.Routes.Any(r => string.Equals(r.RouteId, routeId, StringComparison.OrdinalIgnoreCase))
            || memoryConfig.Routes.Any(r => string.Equals(r.RouteId, routeId, StringComparison.OrdinalIgnoreCase)))
            return Results.Conflict(new { error = $"A route with id '{routeId}' already exists." });

        // Cluster must already exist
        var clusterExists =
            appSettingsConfig.Clusters.Any(c => string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase))
            || memoryConfig.Clusters.Any(c => string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));

        if (!clusterExists)
            return Results.UnprocessableEntity(new { error = $"Cluster '{clusterId}' does not exist. Create it first." });

        var routes = memoryConfig.Routes.ToList();
        routes.Add(new RouteConfig
        {
            RouteId = routeId,
            ClusterId = clusterId,
            Match = new RouteMatch
            {
                Hosts = [host],
                Path = path
            }
        });

        await dataStore.Add<PersistedRoute>("pefi", "routes", new PersistedRoute
        {
            Id = routeId,
            RouteId = routeId,
            ClusterId = clusterId,
            Host = host,
            Path = path
        });

        memoryConfigProvider.Update(routes, memoryConfig.Clusters.ToList());
        return Results.Created($"/routes/{routeId}", new CreateRouteResponse(routeId, clusterId, host, path));
    }
    finally
    {
        configLock.Release();
    }
})
.WithName("Create Route")
.WithOpenApi()
.RequireAuthorization();

app.MapPut("/routes/{routeId}", async (string routeId, UpdateRouteRequest request, InMemoryConfigProvider memoryConfigProvider, IProxyConfigProvider appSettingsConfigProvider, IConfigValidator validator, IDataStore dataStore, SemaphoreSlim configLock, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Host))
        return Results.BadRequest(new { error = "host is required." });
    if (string.IsNullOrWhiteSpace(request.ClusterId))
        return Results.BadRequest(new { error = "clusterId is required." });

    var host = request.Host.Trim();
    var hostToValidate = host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
    if (host != "*" && (!Uri.TryCreate($"http://{hostToValidate}/", UriKind.Absolute, out var hostUri)
        || Uri.CheckHostName(hostUri.Host) == UriHostNameType.Unknown
        || hostUri.AbsolutePath != "/" || hostUri.UserInfo.Length != 0
        || hostUri.Query.Length != 0 || hostUri.Fragment.Length != 0))
        return Results.BadRequest(new { error = "host must be a valid hostname, optionally with a port or wildcard prefix." });

    var path = string.IsNullOrWhiteSpace(request.Path) ? null : request.Path.Trim();

    await configLock.WaitAsync(cancellationToken);
    try
    {
        var staticConfig = appSettingsConfigProvider.GetConfig();
        if (staticConfig.Routes.Any(r => string.Equals(r.RouteId, routeId, StringComparison.OrdinalIgnoreCase)))
            return Results.Conflict(new { error = "Configuration-defined routes cannot be edited here." });

        var memoryConfig = memoryConfigProvider.GetConfig();
        var existing = (await dataStore.Get<PersistedRoute>("pefi", "routes"))
            .FirstOrDefault(r => string.Equals(r.RouteId, routeId, StringComparison.OrdinalIgnoreCase));
        if (existing is null || !memoryConfig.Routes.Any(r => string.Equals(r.RouteId, routeId, StringComparison.OrdinalIgnoreCase)))
            return Results.NotFound(new { error = "Route not found." });

        var clusterId = request.ClusterId.Trim();
        if (!staticConfig.Clusters.Concat(memoryConfig.Clusters).Any(c => string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
            return Results.UnprocessableEntity(new { error = $"Cluster '{clusterId}' does not exist." });

        var replacement = new PersistedRoute
        {
            Id = existing.Id, RouteId = existing.RouteId, DestinationAddress = existing.DestinationAddress,
            ClusterId = clusterId, Host = host, Path = path
        };
        var routeConfig = replacement.ToRouteConfig();
        var errors = await validator.ValidateRouteAsync(routeConfig);
        if (errors.Count > 0)
            return Results.BadRequest(new { error = string.Join(" ", errors.Select(e => e.Message)) });

        var updated = await dataStore.Update("pefi", "routes", (PersistedRoute r) => r.Id == existing.Id, replacement);
        if (updated is null)
            return Results.NotFound(new { error = "Route no longer exists." });

        var routes = memoryConfig.Routes.Select(r => string.Equals(r.RouteId, routeId, StringComparison.OrdinalIgnoreCase) ? routeConfig : r).ToList();
        memoryConfigProvider.Update(routes, memoryConfig.Clusters.ToList());
        return Results.Ok(replacement);
    }
    finally
    {
        configLock.Release();
    }
})
.WithName("Update Route")
.WithSummary("Update a database-backed route")
.WithOpenApi()
.RequireAuthorization();

app.MapPut("/clusters/{clusterId}", async (string clusterId, UpdateClusterRequest request, InMemoryConfigProvider memoryConfigProvider, IProxyConfigProvider appSettingsConfigProvider, IConfigValidator validator, IDataStore dataStore, SemaphoreSlim configLock, CancellationToken cancellationToken) =>
{
    if (request.Destinations is null || request.Destinations.Count == 0)
        return Results.BadRequest(new { error = "At least one destination is required." });

    var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var (key, address) in request.Destinations)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(address))
            return Results.BadRequest(new { error = "Destination names and addresses are required." });
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return Results.BadRequest(new { error = $"Destination '{key}' must be an absolute http/https URL." });
        if (!destinations.TryAdd(key.Trim(), address.Trim().TrimEnd('/')))
            return Results.BadRequest(new { error = $"Duplicate destination name '{key.Trim()}'." });
    }

    await configLock.WaitAsync(cancellationToken);
    try
    {
        if (appSettingsConfigProvider.GetConfig().Clusters.Any(c => string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
            return Results.Conflict(new { error = "Configuration-defined clusters cannot be edited here." });

        var memoryConfig = memoryConfigProvider.GetConfig();
        var existing = (await dataStore.Get<PersistedCluster>("pefi", "clusters"))
            .FirstOrDefault(c => string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));
        if (existing is null || !memoryConfig.Clusters.Any(c => string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase)))
            return Results.NotFound(new { error = "Cluster not found." });

        var replacement = new PersistedCluster { Id = existing.Id, ClusterId = existing.ClusterId, Destinations = destinations };
        var clusterConfig = replacement.ToClusterConfig();
        var errors = await validator.ValidateClusterAsync(clusterConfig);
        if (errors.Count > 0)
            return Results.BadRequest(new { error = string.Join(" ", errors.Select(e => e.Message)) });

        var updated = await dataStore.Update("pefi", "clusters", (PersistedCluster c) => c.Id == existing.Id, replacement);
        if (updated is null)
            return Results.NotFound(new { error = "Cluster no longer exists." });

        var clusters = memoryConfig.Clusters.Select(c => string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase) ? clusterConfig : c).ToList();
        memoryConfigProvider.Update(memoryConfig.Routes.ToList(), clusters);
        return Results.Ok(replacement);
    }
    finally
    {
        configLock.Release();
    }
})
.WithName("Update Cluster")
.WithSummary("Update a database-backed cluster")
.WithOpenApi()
.RequireAuthorization();

app.UseBlazorFrameworkFiles("/dashboard");
app.UseStaticFiles();
app.UseSwagger();
app.UseSwaggerUI();
app.UseRouting();
app.UseOpenTelemetryPrometheusScrapingEndpoint();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    var isProtectedApi = path.StartsWithSegments("/routes")
        || path.StartsWithSegments("/clusters")
        || path.Equals("/auth/logout");
    var isUnsafeMethod = HttpMethods.IsPost(context.Request.Method)
        || HttpMethods.IsPut(context.Request.Method)
        || HttpMethods.IsPatch(context.Request.Method)
        || HttpMethods.IsDelete(context.Request.Method);
    if (isProtectedApi && isUnsafeMethod)
    {
        try
        {
            await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error = "A valid antiforgery token is required." });
            return;
        }
    }

    await next();
});
app.MapReverseProxy(pipeline =>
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
                        return !string.Equals(name, DashboardAuthenticationCookieName, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(name, DashboardAntiforgeryCookieName, StringComparison.OrdinalIgnoreCase);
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

app.MapFallbackToFile("/dashboard/{**path:nonfile}", "dashboard/index.html");
app.MapFallbackToFile("/dashboard", "dashboard/index.html");
app.Run();

public record CreateClusterRequest(string? ClusterId, Dictionary<string, string>? Destinations);
public record CreateRouteRequest(string? RouteId, string? ClusterId, string? Host, string? Path);
public record CreateRouteResponse(string RouteId, string ClusterId, string Host, string? Path);
/// <summary>Fields to replace on a database-backed route.</summary>
public sealed record UpdateRouteRequest(string? ClusterId, string? Host, string? Path);
/// <summary>Destinations to replace on a database-backed cluster.</summary>
public sealed record UpdateClusterRequest(Dictionary<string, string>? Destinations);
public sealed record DashboardLoginRequest(string? Username, string? Password);
public sealed record DashboardCredentials(string Username, string PasswordHash);

public partial class Program { }

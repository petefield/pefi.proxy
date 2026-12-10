using System.Diagnostics.Metrics;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using PeFi.Proxy;
using PeFi.Proxy.Api.Endpoints;
using PeFi.Proxy.Application.Management;
using PeFi.Proxy.Infrastructure;
using Serilog;
using Serilog.Enrichers.Span;
using Serilog.Formatting.Compact;

const string DashboardAuthenticationCookieName = DashboardCookieNames.Authentication;
const string DashboardAntiforgeryCookieName = DashboardCookieNames.Antiforgery;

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
    options.ListenAnyIP(httpPort);

    if (tlsCertificateSelector.HasCertificates)
    {
        options.ConfigureHttpsDefaults(httpsOptions =>
        {
            Console.WriteLine("TLS certificates loaded. HTTPS will be enabled.");
            httpsOptions.ServerCertificateSelector = (_, serverName) =>
            {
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
    .ConfigureResource(resource => resource.AddService("pefi-proxy"))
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
        tracing.AddAspNetCoreInstrumentation(options =>
        {
            options.EnrichWithHttpRequest = (activity, request) =>
            {
                activity.SetTag("proxy.host", request.Host.Value);
            };
        });
        tracing.AddHttpClientInstrumentation();
        tracing.AddOtlpExporter(options => options.Endpoint = new Uri(otlpEndpoint));
    });
builder.Services.AddReverseProxy()
    .LoadFromMemory([], [])
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
builder.Services.AddPeFiProxyInfrastructure(builder.Configuration);
builder.Services.AddSingleton<ProxyManagementService>();

var app = builder.Build();
_ = app.Services.GetRequiredService<DashboardCredentials>();
if (tlsCertificateSelector.HasCertificates)
    app.Lifetime.ApplicationStopping.Register(tlsCertificateSelector.Dispose);

app.MapGetConfigEndpoint();
app.MapGetClustersEndpoint();
app.MapGetRoutesEndpoint();
app.MapGetAuthenticationStatusEndpoint();
app.MapGetAntiforgeryTokenEndpoint();
app.MapDashboardLoginEndpoint();
app.MapDashboardLogoutEndpoint();
app.MapCreateClusterEndpoint();
app.MapCreateRouteEndpoint();
app.MapUpdateRouteEndpoint();
app.MapUpdateClusterEndpoint();
app.MapDeleteRouteEndpoint();
app.MapDeleteClusterEndpoint();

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
app.MapReverseProxyEndpoint(requestCounter, requestDuration);
app.MapDashboardFallbackEndpoint();
app.MapDashboardRootEndpoint();
app.Run();

public partial class Program { }

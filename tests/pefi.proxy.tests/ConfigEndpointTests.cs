using System.Net;
using System.Net.Http.Json;
using System.Linq.Expressions;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Dashboard;
using pefi.persistence;
using PeFi.Proxy.Models;
using Xunit;

namespace PeFi.Proxy.Tests;

public class ConfigEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly List<PersistedRoute> _routes = [];
    private readonly List<PersistedCluster> _clusters = [];
    private readonly int _upstreamPort = GetAvailablePort();

    public ConfigEndpointTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((context, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MongoDB:ConnectionString"] = "mongodb://localhost:27017",
                    ["DashboardAuth:Username"] = "admin",
                    ["DashboardAuth:Password"] = "test-dashboard-password",
                    ["ReverseProxy:Routes:static-test:ClusterId"] = "static-test",
                    ["ReverseProxy:Routes:static-test:Match:Hosts:0"] = "static-test.example.com",
                    ["ReverseProxy:Clusters:static-test:Destinations:destination1:Address"] = $"http://127.0.0.1:{_upstreamPort}",
                });
            });

            builder.ConfigureServices(services =>
            {
                var dataStore = Substitute.For<IDataStore>();
                var routes = _routes;
                var clusters = _clusters;
                dataStore.Get<PersistedRoute>(Arg.Any<string>(), Arg.Any<string>())
                    .Returns(_ => Task.FromResult<IEnumerable<PersistedRoute>>(routes.ToArray()));
                dataStore.Get<PersistedCluster>(Arg.Any<string>(), Arg.Any<string>())
                    .Returns(_ => Task.FromResult<IEnumerable<PersistedCluster>>(clusters.ToArray()));
                dataStore.Add<PersistedRoute>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PersistedRoute>())
                    .Returns(call => { var item = call.ArgAt<PersistedRoute>(2); routes.Add(item); return Task.FromResult(item); });
                dataStore.Add<PersistedCluster>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PersistedCluster>())
                    .Returns(call => { var item = call.ArgAt<PersistedCluster>(2); clusters.Add(item); return Task.FromResult(item); });
                dataStore.Update<PersistedRoute>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Expression<Func<PersistedRoute, bool>>>(), Arg.Any<PersistedRoute>())
                    .Returns(call =>
                    {
                        var index = routes.FindIndex(r => call.ArgAt<Expression<Func<PersistedRoute, bool>>>(2).Compile()(r));
                        if (index < 0) return Task.FromResult<PersistedRoute?>(null);
                        routes[index] = call.ArgAt<PersistedRoute>(3);
                        return Task.FromResult<PersistedRoute?>(routes[index]);
                    });
                dataStore.Update<PersistedCluster>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Expression<Func<PersistedCluster, bool>>>(), Arg.Any<PersistedCluster>())
                    .Returns(call =>
                    {
                        var index = clusters.FindIndex(c => call.ArgAt<Expression<Func<PersistedCluster, bool>>>(2).Compile()(c));
                        if (index < 0) return Task.FromResult<PersistedCluster?>(null);
                        clusters[index] = call.ArgAt<PersistedCluster>(3);
                        return Task.FromResult<PersistedCluster?>(clusters[index]);
                    });
                dataStore.Delete<PersistedRoute>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Expression<Func<PersistedRoute, bool>>>())
                    .Returns(call =>
                    {
                        var predicate = call.ArgAt<Expression<Func<PersistedRoute, bool>>>(2).Compile();
                        routes.RemoveAll(route => predicate(route));
                        return Task.CompletedTask;
                    });
                dataStore.Delete<PersistedCluster>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Expression<Func<PersistedCluster, bool>>>())
                    .Returns(call =>
                    {
                        var predicate = call.ArgAt<Expression<Func<PersistedCluster, bool>>>(2).Compile();
                        clusters.RemoveAll(cluster => predicate(cluster));
                        return Task.CompletedTask;
                    });
                services.AddSingleton(dataStore);
            });
        });
    }

    [Fact]
    public async Task GetConfig_ReturnsOk()
    {
        var client = await CreateAuthenticatedClientAsync();
        var response = await client.GetAsync("/config");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SwaggerDocument_ContainsDashboardEndpointsAndSummaries()
    {
        using var response = await _factory.CreateClient().GetAsync("/swagger/v1/swagger.json");
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        foreach (var path in new[]
        {
            "/config",
            "/clusters",
            "/routes",
            "/clusters/{clusterId}",
            "/routes/{routeId}",
            "/auth/status",
            "/auth/csrf",
            "/auth/login",
            "/auth/logout"
        })
            Assert.True(paths.TryGetProperty(path, out _), $"Swagger is missing '{path}'.");

        Assert.True(paths.GetProperty("/routes/{routeId}").TryGetProperty("delete", out _));
        Assert.True(paths.GetProperty("/clusters/{clusterId}").TryGetProperty("delete", out _));
        Assert.Equal(
            "Get the merged static and database-backed proxy configuration",
            paths.GetProperty("/config").GetProperty("get").GetProperty("summary").GetString());
    }

    [Fact]
    public async Task DashboardApi_RequiresLogin_AndSupportsCsrfProtectedLogout()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/config")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/routes")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/clusters")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync("/routes/unauthorized")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync("/clusters/unauthorized")).StatusCode);

        var invalidLogin = await client.PostAsJsonAsync("/auth/login", new { username = "admin", password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, invalidLogin.StatusCode);

        var login = await client.PostAsJsonAsync("/auth/login", new { username = "admin", password = "test-dashboard-password" });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var authCookie = Assert.Single(login.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", authCookie, StringComparison.OrdinalIgnoreCase);
        var status = await client.GetFromJsonAsync<AuthenticationStatus>("/auth/status");
        Assert.True(status!.Authenticated);

        await client.GetFromJsonAsync<CsrfTokenResponse>("/auth/csrf");
        using var upstream = new HttpListener();
        upstream.Prefixes.Add($"http://127.0.0.1:{_upstreamPort}/");
        upstream.Start();
        var upstreamRequestTask = upstream.GetContextAsync();
        using var publicProxyRequest = new HttpRequestMessage(HttpMethod.Get, "/");
        publicProxyRequest.Headers.Host = "static-test.example.com";
        var proxyResponseTask = client.SendAsync(publicProxyRequest);
        var upstreamRequest = await upstreamRequestTask.WaitAsync(TimeSpan.FromSeconds(5));
        var forwardedCookies = upstreamRequest.Request.Headers["Cookie"] ?? "";
        Assert.DoesNotContain("pefi.dashboard.auth", forwardedCookies, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pefi.dashboard.csrf", forwardedCookies, StringComparison.OrdinalIgnoreCase);
        upstreamRequest.Response.StatusCode = (int)HttpStatusCode.OK;
        upstreamRequest.Response.Close();
        using var proxyResponse = await proxyResponseTask;
        Assert.Equal(HttpStatusCode.OK, proxyResponse.StatusCode);

        var csrfRequired = await client.PostAsJsonAsync("/clusters", new { clusterId = "csrf-test", destinations = new Dictionary<string, string> { ["one"] = "http://localhost:1234" } });
        Assert.Equal(HttpStatusCode.BadRequest, csrfRequired.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync("/routes/csrf-test")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/auth/logout", null)).StatusCode);

        using var logout = await client.PostWithAntiforgeryAsync("/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        status = await client.GetFromJsonAsync<AuthenticationStatus>("/auth/status");
        Assert.False(status!.Authenticated);
    }

    [Fact]
    public async Task AuthenticationCookie_IsSecureOutsideDevelopment()
    {
        using var productionFactory = _factory.WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var client = productionFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

        var response = await client.PostAsJsonAsync("/auth/login", new { username = "admin", password = "test-dashboard-password" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var authCookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("secure", authCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetConfig_ReturnsJsonWithRoutesAndClusters()
    {
        var client = await CreateAuthenticatedClientAsync();
        var response = await client.GetAsync("/config");
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<ConfigResponse>();
        Assert.NotNull(body);
        Assert.NotNull(body.routes);
        Assert.NotNull(body.clusters);
    }

    [Fact]
    public async Task GetConfig_IncludesStaticRoutesFromConfiguration()
    {
        var client = await CreateAuthenticatedClientAsync();
        var response = await client.GetAsync("/config");
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<ConfigResponse>();
        Assert.NotNull(body);
        Assert.Contains(body.routes, r => r.routeId == "static-test");
    }

    [Fact]
    public async Task GetConfig_ContentTypeIsJson()
    {
        var client = await CreateAuthenticatedClientAsync();
        var response = await client.GetAsync("/config");
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task CreateCluster_ReturnsCreated()
    {
        var client = await CreateAuthenticatedClientAsync();
        var response = await PostJsonAsync(client, "/clusters", new
        {
            clusterId = "test-cluster",
            destinations = new Dictionary<string, string> { ["destination1"] = "http://host.docker.internal:9090" }
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task CreateCluster_AppearsInConfig()
    {
        var client = await CreateAuthenticatedClientAsync();
        await PostJsonAsync(client, "/clusters", new
        {
            clusterId = "cluster-for-config-test",
            destinations = new Dictionary<string, string> { ["destination1"] = "http://host.docker.internal:9091" }
        });

        var configResponse = await client.GetAsync("/config");
        var body = await configResponse.Content.ReadFromJsonAsync<ConfigResponse>();
        Assert.NotNull(body);
        Assert.Contains(body.clusters, c => c.clusterId == "cluster-for-config-test");
    }

    [Fact]
    public async Task CreateRoute_WithExistingCluster_AddsRouteToConfig()
    {
        var client = await CreateAuthenticatedClientAsync();

        await PostJsonAsync(client, "/clusters", new
        {
            clusterId = "my-cluster",
            destinations = new Dictionary<string, string> { ["destination1"] = "http://host.docker.internal:7070" }
        });

        var createResponse = await PostJsonAsync(client, "/routes", new
        {
            routeId = "new-route",
            clusterId = "my-cluster",
            host = "new-route.pefi.co.uk",
            path = "/api/{**catch-all}"
        });

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        var configResponse = await client.GetAsync("/config");
        var body = await configResponse.Content.ReadFromJsonAsync<ConfigResponse>();
        Assert.NotNull(body);
        Assert.Contains(body.routes, r => r.routeId == "new-route" && r.clusterId == "my-cluster");
    }

    [Fact]
    public async Task CreateRoute_WithNonExistentCluster_ReturnsUnprocessableEntity()
    {
        var client = await CreateAuthenticatedClientAsync();
        var response = await PostJsonAsync(client, "/routes", new
        {
            routeId = "orphan-route",
            clusterId = "does-not-exist",
            host = "orphan.pefi.co.uk"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task CreateRoute_WithExistingRouteId_ReturnsConflict()
    {
        var client = await CreateAuthenticatedClientAsync();
        var response = await PostJsonAsync(client, "/routes", new
        {
            routeId = "static-test",
            clusterId = "static-test",
            host = "duplicate.pefi.co.uk"
        });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task CreateCluster_WithoutDestinations_ReturnsBadRequest()
    {
        var client = await CreateAuthenticatedClientAsync();
        var response = await PostJsonAsync(client, "/clusters", new
        {
            clusterId = "empty-cluster",
            destinations = new Dictionary<string, string>()
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UpdateRoute_AndCluster_ChangesActiveAndPersistedConfiguration()
    {
        var client = await CreateAuthenticatedClientAsync();
        (await PostJsonAsync(client, "/clusters", new { clusterId = "edit-cluster", destinations = new Dictionary<string, string> { ["old"] = "http://localhost:1111" } })).EnsureSuccessStatusCode();
        (await PostJsonAsync(client, "/routes", new { routeId = "edit-route", clusterId = "edit-cluster", host = "old.example.com" })).EnsureSuccessStatusCode();

        var clusterResponse = await PutJsonAsync(client, "/clusters/edit-cluster", new { destinations = new Dictionary<string, string> { ["new"] = "http://localhost:2222" } });
        var routeResponse = await PutJsonAsync(client, "/routes/edit-route", new { clusterId = "static-test", host = "new.example.com", path = "/api/{**catch-all}" });
        Assert.Equal(HttpStatusCode.OK, clusterResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, routeResponse.StatusCode);

        var config = await client.GetFromJsonAsync<ConfigResponse>("/config");
        var route = Assert.Single(config!.routes, r => r.routeId == "edit-route");
        Assert.Equal("static-test", route.clusterId);
        Assert.Equal("new.example.com", Assert.Single(route.match!.hosts!));
        Assert.Equal("/api/{**catch-all}", route.match.path);
        var cluster = Assert.Single(config.clusters, c => c.clusterId == "edit-cluster");
        Assert.Equal("http://localhost:2222", cluster.destinations!["new"].address);

        using var restartedFactory = _factory.WithWebHostBuilder(_ => { });
        var restartedClient = await CreateAuthenticatedClientAsync(restartedFactory);
        var reloaded = await restartedClient.GetFromJsonAsync<ConfigResponse>("/config");
        var reloadedRoute = Assert.Single(reloaded!.routes, r => r.routeId == "edit-route");
        Assert.Equal("new.example.com", Assert.Single(reloadedRoute.match!.hosts!));
        Assert.Equal("static-test", reloadedRoute.clusterId);
        var reloadedCluster = Assert.Single(reloaded.clusters, c => c.clusterId == "edit-cluster");
        Assert.Equal("http://localhost:2222", reloadedCluster.destinations!["new"].address);
    }

    [Fact]
    public async Task Update_RejectsStaticMissingAndInvalidEntries()
    {
        var client = await CreateAuthenticatedClientAsync();
        var route = new { clusterId = "static-test", host = "example.com", path = (string?)null };
        var cluster = new { destinations = new Dictionary<string, string> { ["one"] = "http://localhost:1234" } };
        Assert.Equal(HttpStatusCode.Conflict, (await PutJsonAsync(client, "/routes/static-test", route)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutJsonAsync(client, "/clusters/static-test", cluster)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutJsonAsync(client, "/routes/missing", route)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutJsonAsync(client, "/clusters/missing", cluster)).StatusCode);

        (await PostJsonAsync(client, "/clusters", new { clusterId = "valid", destinations = new Dictionary<string, string> { ["one"] = "http://localhost:1234" } })).EnsureSuccessStatusCode();
        (await PostJsonAsync(client, "/routes", new { routeId = "valid", clusterId = "valid", host = "valid.example.com" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutJsonAsync(client, "/routes/valid", new { clusterId = "missing", host = "valid.example.com" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutJsonAsync(client, "/routes/valid", new { clusterId = "valid", host = "invalid host!" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutJsonAsync(client, "/routes/valid", new { clusterId = "valid", host = "valid.example.com", path = "/invalid/{" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutJsonAsync(client, "/clusters/valid", new { destinations = new Dictionary<string, string> { ["one"] = "not-a-url" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutJsonAsync(client, "/clusters/valid", new { destinations = new Dictionary<string, string> { ["one"] = "http://localhost:1", [" ONE "] = "http://localhost:2" } })).StatusCode);
        var config = await client.GetFromJsonAsync<ConfigResponse>("/config");
        Assert.Equal("valid.example.com", Assert.Single(Assert.Single(config!.routes, r => r.routeId == "valid").match!.hosts!));
        Assert.Equal("http://localhost:1234", Assert.Single(config.clusters, c => c.clusterId == "valid").destinations!["one"].address);
    }

    [Fact]
    public async Task Update_WhenPersistedRecordDisappears_DoesNotChangeActiveConfiguration()
    {
        var client = await CreateAuthenticatedClientAsync();
        (await PostJsonAsync(client, "/clusters", new { clusterId = "vanished", destinations = new Dictionary<string, string> { ["one"] = "http://localhost:1234" } })).EnsureSuccessStatusCode();
        var dataStore = _factory.Services.GetRequiredService<IDataStore>();
        dataStore.Update<PersistedCluster>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Expression<Func<PersistedCluster, bool>>>(), Arg.Any<PersistedCluster>())
            .Returns(Task.FromResult<PersistedCluster?>(null));

        var response = await PutJsonAsync(client, "/clusters/vanished", new { destinations = new Dictionary<string, string> { ["new"] = "http://localhost:5678" } });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var config = await client.GetFromJsonAsync<ConfigResponse>("/config");
        Assert.Equal("http://localhost:1234", Assert.Single(config!.clusters, c => c.clusterId == "vanished").destinations!["one"].address);
    }

    [Fact]
    public async Task DeleteRoute_RemovesDatabaseRouteAndProtectsConfigurationRoutes()
    {
        var client = await CreateAuthenticatedClientAsync();
        (await PostJsonAsync(client, "/clusters", new
        {
            clusterId = "route-delete-cluster",
            destinations = new Dictionary<string, string> { ["one"] = "http://localhost:1234" }
        })).EnsureSuccessStatusCode();
        (await PostJsonAsync(client, "/routes", new
        {
            routeId = "route-to-delete",
            clusterId = "route-delete-cluster",
            host = "delete.example.com"
        })).EnsureSuccessStatusCode();

        using var response = await client.DeleteWithAntiforgeryAsync("/routes/route-to-delete");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var config = await client.GetFromJsonAsync<ConfigResponse>("/config");
        Assert.DoesNotContain(config!.routes, route => route.routeId == "route-to-delete");
        var persistedRoutes = await client.GetFromJsonAsync<PersistedRouteResponse[]>("/routes");
        Assert.DoesNotContain(persistedRoutes!, route => route.routeId == "route-to-delete");

        Assert.Equal(HttpStatusCode.Conflict,
            (await client.DeleteWithAntiforgeryAsync("/routes/static-test")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.DeleteWithAntiforgeryAsync("/routes/missing-route")).StatusCode);
    }

    [Fact]
    public async Task DeleteCluster_RejectsInUseClustersThenDeletesWhenUnused()
    {
        var client = await CreateAuthenticatedClientAsync();
        (await PostJsonAsync(client, "/clusters", new
        {
            clusterId = "cluster-to-delete",
            destinations = new Dictionary<string, string> { ["one"] = "http://localhost:1234" }
        })).EnsureSuccessStatusCode();
        (await PostJsonAsync(client, "/routes", new
        {
            routeId = "route-using-delete-cluster",
            clusterId = "cluster-to-delete",
            host = "in-use.example.com"
        })).EnsureSuccessStatusCode();

        using var inUseResponse = await client.DeleteWithAntiforgeryAsync("/clusters/cluster-to-delete");
        Assert.Equal(HttpStatusCode.Conflict, inUseResponse.StatusCode);
        Assert.Contains("route-using-delete-cluster", await inUseResponse.Content.ReadAsStringAsync());

        using var deleteRouteResponse = await client.DeleteWithAntiforgeryAsync("/routes/route-using-delete-cluster");
        Assert.Equal(HttpStatusCode.NoContent, deleteRouteResponse.StatusCode);
        using var deleteClusterResponse = await client.DeleteWithAntiforgeryAsync("/clusters/cluster-to-delete");
        Assert.Equal(HttpStatusCode.NoContent, deleteClusterResponse.StatusCode);

        var config = await client.GetFromJsonAsync<ConfigResponse>("/config");
        Assert.DoesNotContain(config!.routes, route => route.routeId == "route-using-delete-cluster");
        Assert.DoesNotContain(config.clusters, cluster => cluster.clusterId == "cluster-to-delete");
        var persistedClusters = await client.GetFromJsonAsync<PersistedClusterResponse[]>("/clusters");
        Assert.DoesNotContain(persistedClusters!, cluster => cluster.clusterId == "cluster-to-delete");

        Assert.Equal(HttpStatusCode.Conflict,
            (await client.DeleteWithAntiforgeryAsync("/clusters/static-test")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.DeleteWithAntiforgeryAsync("/clusters/missing-cluster")).StatusCode);
    }

    // Simple response models for deserialization
    private record ConfigResponse(RouteEntry[] routes, ClusterEntry[] clusters);
    private record RouteEntry(string routeId, string clusterId, MatchEntry? match);
    private record MatchEntry(string[]? hosts, string? path);
    private record ClusterEntry(string clusterId, Dictionary<string, DestinationEntry>? destinations);
    private record DestinationEntry(string? address);
    private record PersistedRouteResponse(string routeId);
    private record PersistedClusterResponse(string clusterId);
    private record AuthenticationStatus(bool Authenticated);

    private async Task<HttpClient> CreateAuthenticatedClientAsync(WebApplicationFactory<Program>? factory = null)
    {
        var client = (factory ?? _factory).CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new
        {
            username = "admin",
            password = "test-dashboard-password"
        });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    private static Task<HttpResponseMessage> PostJsonAsync<T>(HttpClient client, string path, T body)
        => client.PostJsonWithAntiforgeryAsync(path, body);

    private static Task<HttpResponseMessage> PutJsonAsync<T>(HttpClient client, string path, T body)
        => client.PutJsonWithAntiforgeryAsync(path, body);

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private record CsrfTokenResponse(string? RequestToken);
}

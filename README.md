# pefi.proxy

A dynamic reverse proxy built with [.NET 9](https://dotnet.microsoft.com/) and [YARP (Yet Another Reverse Proxy)](https://microsoft.github.io/reverse-proxy/). It automatically discovers and routes HTTP traffic to microservices based on hostname matching, integrating with a central Service Manager API and RabbitMQ for real-time configuration updates.

## Features

- **Dynamic routing** -- Routes are updated automatically when services are registered or deregistered via the Service Manager API.
- **Real-time configuration** -- Listens to RabbitMQ events (`events.service.#`) and refreshes in-memory YARP configuration without downtime.
- **Static routes** -- Routes can be defined via environment variables or `appsettings.json` for services that are always present.
- **Dashboard** -- Embedded Blazor WebAssembly UI at `/dashboard` for viewing active routes and cluster mappings.
- **Dashboard management** -- Browse individual route and cluster detail pages, and create or edit database-backed configuration.
- **Docker-ready** -- Multi-stage Dockerfile included with secure secret handling for private NuGet feeds.
- **OpenAPI/Swagger** -- Built-in Swagger UI for exploring the proxy's own endpoints.

## Architecture

```
                     pefi.proxy (API / composition root)
                    /                            \
          Application                    Infrastructure
               |                          /           \
             Domain                Persistence        YARP
```

The projects are separated by responsibility and compile-time dependencies:

| Project | Responsibility |
|---|---|
| `src/PeFi.Proxy.Api/pefi.proxy.csproj` | ASP.NET Core host, middleware, authentication setup, and endpoint composition. Each HTTP endpoint mapping lives in its own file under `src/PeFi.Proxy.Api/Endpoints`. |
| `PeFi.Proxy.Application` | Proxy management use cases and repository/runtime-configuration interfaces. Depends only on Domain. |
| `PeFi.Proxy.Domain` | Route and cluster domain entities, with no framework or persistence dependencies. |
| `PeFi.Proxy.Infrastructure` | Adapters for `pefi.persistence`, YARP configuration and validation, startup configuration loading, and TLS certificates. Implements Application interfaces. |

Dependencies point inward: Infrastructure and Application depend on Domain, while the API composes the implementations and delegates endpoint work to Application use cases. Endpoint files handle HTTP-specific concerns such as authorization and status-code mapping; `ProxyManagementService` owns management workflows.

## Prerequisites

| Requirement | Version |
|---|---|
| .NET SDK | 9.0+ |
| RabbitMQ | Any recent version |
| Service Manager API | [pefi.servicemanager](https://github.com/petefield) |
| Docker | Optional, for containerised deployment |

## Configuration

Configuration is loaded from `appsettings.json`, environment-specific overrides (`appsettings.{Environment}.json`), and environment variables. Environment variables use double-underscore (`__`) as the section separator.

| Setting | Environment Variable | Description |
|---|---|---|
| `Messaging:address` | `Messaging__address` | RabbitMQ broker hostname or IP |
| `Messaging:username` | `Messaging__username` | RabbitMQ username |
| `Messaging:password` | `Messaging__password` | RabbitMQ password |
| `DashboardAuth:Username` | `DashboardAuth__Username` | Single dashboard administrator username |
| `DashboardAuth:Password` | `DashboardAuth__Password` | Dashboard administrator password; required at startup |

The dashboard and its configuration APIs require sign-in. Configure a strong, unique password in your ignored `.env` file or provide it through your deployment secret manager; the application refuses to start if either credential is missing. For example, generate a password with `openssl rand -base64 36`. Do not commit the password. Sign-in uses an HTTP-only, same-site cookie, and state-changing management requests require an antiforgery token. In production the auth cookie is marked `Secure`, so serve the dashboard over HTTPS. Public reverse-proxy traffic remains unauthenticated.

### TLS termination

The proxy can terminate TLS for multiple hostnames by loading one or more certificates and selecting the right certificate using SNI. Forwarding to upstream destinations remains unchanged (typically `http://...` cluster addresses).

You can either configure certificates explicitly, or point to a directory and let the proxy load all `.pfx`/`.p12`/`.pem` files from it.

```bash
Tls__Certificates__0__Path=/certs/pub.the-fields.net.pfx
Tls__Certificates__0__Password=changeit
Tls__Certificates__0__Hosts__0=pub.the-fields.net

Tls__Certificates__1__Path=/certs/tour.pefi.co.uk.pfx
Tls__Certificates__1__Password=changeit
Tls__Certificates__1__Hosts__0=tour.pefi.co.uk

Tls__Certificates__2__Path=/certs/pem.pefi.co.uk.pem
Tls__Certificates__2__KeyPath=/certs/pem.pefi.co.uk.key
Tls__Certificates__2__Hosts__0=pem.pefi.co.uk
```

The first configured certificate is used as the default when SNI is not provided or no host-specific match is found.
Keep certificate passwords out of source control (for example via environment variables, Docker/Kubernetes secrets, or another secret manager).

**Directory-based loading:**

```bash
Tls__Directory=/certs
Tls__DirectoryPassword=changeit
```

When using `Tls:Directory`, hostnames are inferred from each certificate (DNS name / SAN entries), and the first loaded certificate is used as the default fallback. For PEM certificates, the proxy uses a matching `.key` file with the same filename when present.

### Static Routes

Static routes can be configured via environment variables (recommended for Docker) or in `appsettings.json`.
Configuration-defined routes and clusters are shown as read-only in the dashboard. Database-backed entries can be edited without changing their IDs; changes are saved and applied to the proxy.

**Via environment variables (`.env` file):**

```bash
ReverseProxy__Routes__my-service__ClusterId=my-service
ReverseProxy__Routes__my-service__Match__Hosts__0=my-service.pefi.co.uk
ReverseProxy__Clusters__my-service__Destinations__destination1__Address=http://host.docker.internal:7005
```

**Via `appsettings.json`:**

```json
{
  "ReverseProxy": {
    "Routes": {
      "my-service": {
        "ClusterId": "my-service",
        "Match": {
          "Hosts": ["my-service.pefi.co.uk"]
        }
      }
    },
    "Clusters": {
      "my-service": {
        "Destinations": {
          "destination1": {
            "Address": "http://host.docker.internal:7005"
          }
        }
      }
    }
  }
}
```

## Getting Started

### Running with Docker Compose

The quickest way to run the proxy:

```bash
# Copy the example env file and edit as needed
cp .env.example .env
# Set DashboardAuth__Username and DashboardAuth__Password in .env before starting

# Start the proxy
docker compose up -d
```

This starts **pefi.proxy** on `http://localhost:5053` (dashboard at `/dashboard`, config API at `/config`, reverse proxy). Use HTTPS for dashboard sign-in in production. RabbitMQ is expected to be running separately. Configure routes in the `.env` file.

To stop:

```bash
docker compose down
```

### Running locally

```bash
# Clone the repository
git clone https://github.com/petefield/pefi.proxy.git
cd pefi.proxy

# Set required environment variables (or configure in launchSettings.json)
export Messaging__address=localhost
export Messaging__username=guest
export Messaging__password=guest

# Run the application
dotnet run --project src/PeFi.Proxy.Api/pefi.proxy.csproj
```

The proxy will start on `http://localhost:5053` (or the port configured in `launchSettings.json`). The dashboard is available at `/dashboard` and the config API at `/config`.

### Running with Docker

```bash
# Build the image (requires a GitHub token for private NuGet packages)
docker build --secret id=github_token,env=GITHUB_TOKEN \
             -f src/Dockerfile -t pefi-proxy:latest .

# Run the container
docker run -p 5053:8080 \
  -e "Messaging__address=host.docker.internal" \
  -e "Messaging__username=guest" \
  -e "Messaging__password=guest" \
  --add-host=host.docker.internal:host-gateway \
  pefi-proxy:latest
```

## API Endpoints

| Endpoint | Method | Description |
|---|---|---|
| `/dashboard` | GET | Blazor WASM dashboard for viewing routes |
| `/dashboard/routes` | GET | Dashboard routes page |
| `/config` | GET | Returns the current merged proxy configuration (routes + clusters) |
| `/routes` | GET, POST | Lists persisted routes or creates a route |
| `/routes/{routeId}` | PUT | Updates a persisted route's host, path and cluster |
| `/clusters` | GET, POST | Lists persisted clusters or creates a cluster |
| `/clusters/{clusterId}` | PUT | Replaces a persisted cluster's destinations |
| `/swagger` | GET | Swagger UI for exploring available endpoints |

## Testing

The solution includes an xUnit test project covering the main components of the proxy.

```bash
# Run all tests
dotnet test tests/pefi.proxy.tests/pefi.proxy.tests.csproj
```

| Test class | What it covers |
|---|---|
| `MappersTests` | Unit tests for `Mappers.cs` -- verifies that service responses are correctly converted to YARP `RouteConfig` and `ClusterConfig` instances, including null-safety for missing hostname or port. |
| `ProxyConfigUpdaterTests` | Unit tests for `ProxyConfigUpdater` -- verifies RabbitMQ topic creation, subscription to `events.service.#`, startup service loading, and in-memory config updates (filtering services with null hostname/port). |
| `ConfigEndpointTests` | Integration tests using `WebApplicationFactory<Program>` -- verifies that the `/config` endpoint returns HTTP 200 with a JSON body containing routes and clusters, and that static routes from `appsettings.json` are present. |

Dependencies used in tests: [xUnit](https://xunit.net/), [NSubstitute](https://nsubstitute.github.io/), and `Microsoft.AspNetCore.Mvc.Testing`.

## Project Structure

```
pefi.proxy/
├── Dashboard/
│   ├── Layout/                          # Blazor layout and nav components
│   ├── Pages/                           # Dashboard pages (Home, Routes)
│   ├── wwwroot/                         # Static assets (CSS, icons)
│   ├── Program.cs                       # Blazor WASM entry point
│   └── Dashboard.csproj                 # Blazor WebAssembly project
├── src/
│   ├── Services/
│   │   ├── ServiceManager.cs            # Auto-generated Service Manager HTTP client
│   │   └── service_mgr_openapi.json     # Service Manager OpenAPI specification
│   ├── Program.cs                       # Application entry point and DI setup
│   ├── ProxyConfigUpdater.cs            # Background service for real-time config updates
│   ├── ServiceCollectionExtensions.cs   # Messaging DI extensions
│   ├── Mappers.cs                       # Maps service responses to YARP route/cluster config
│   ├── GenerateHttpClientAttribute.cs   # Marker for the pefi.http source generator
│   ├── appsettings.json                 # Default configuration and static routes
│   ├── Dockerfile                       # Multi-stage Docker build
│   └── pefi.proxy.csproj               # Project file (.NET 9.0)
├── tests/
│   └── pefi.proxy.tests/
│       ├── MappersTests.cs              # Unit tests for route/cluster mapping
│       ├── ProxyConfigUpdaterTests.cs   # Unit tests for the background config updater
│       ├── ConfigEndpointTests.cs       # Integration tests for the /config endpoint
│       ├── MockHttpMessageHandler.cs    # Fake HTTP handler used in tests
│       └── pefi.proxy.tests.csproj     # Test project file (xUnit, NSubstitute)
├── .env.example                         # Example environment configuration
├── docker-compose.yml                   # Docker Compose for running the proxy
└── LICENSE                              # GNU AGPLv3
```

## Key Dependencies

| Package | Purpose |
|---|---|
| `Yarp.ReverseProxy` | Core reverse proxy framework |
| `pefi.messaging.rabbit` | RabbitMQ messaging integration |
| `pefi.http` | Source-generator-based HTTP client from OpenAPI specs |
| `Swashbuckle.AspNetCore` | Swagger/OpenAPI UI |

## License

This project is licensed under the [GNU Affero General Public License v3.0](LICENSE). Any modifications to this software that are used to provide a network service must be made available under the same license.

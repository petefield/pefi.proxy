using pefi.persistence;
using PeFi.Proxy.Application.Abstractions;
using PeFi.Proxy.Domain.Models;
using PeFi.Proxy.Models;

namespace PeFi.Proxy.Infrastructure.Persistence;

internal sealed class PersistedRouteRepository(IDataStore dataStore) : IRouteRepository, IRouteDeletionRepository
{
    public async Task<IReadOnlyList<Route>> GetAllAsync()
        => (await dataStore.Get<PersistedRoute>("pefi", "routes"))
            .Select(ToDomain)
            .ToArray();

    public async Task AddAsync(Route route)
        => await dataStore.Add("pefi", "routes", ToPersistence(route));

    public async Task<Route?> UpdateAsync(string id, Route route)
    {
        var updated = await dataStore.Update(
            "pefi",
            "routes",
            (PersistedRoute current) => current.Id == id,
            ToPersistence(route));
        return updated is null ? null : ToDomain(updated);
    }

    public async Task DeleteAsync(string id)
        => await dataStore.Delete<PersistedRoute>(
            "pefi",
            "routes",
            current => current.Id == id);

    private static Route ToDomain(PersistedRoute route)
        => new(route.Id, route.RouteId, route.ClusterId, route.Host, route.DestinationAddress, route.Path);

    private static PersistedRoute ToPersistence(Route route)
        => new()
        {
            Id = route.Id,
            RouteId = route.RouteId,
            ClusterId = route.ClusterId,
            Host = route.Host,
            DestinationAddress = route.DestinationAddress,
            Path = route.Path
        };
}

using pefi.persistence;
using PeFi.Proxy.Application.Abstractions;
using PeFi.Proxy.Domain.Models;
using PeFi.Proxy.Models;

namespace PeFi.Proxy.Infrastructure.Persistence;

internal sealed class PersistedClusterRepository(IDataStore dataStore) : IClusterRepository, IClusterDeletionRepository
{
    public async Task<IReadOnlyList<Cluster>> GetAllAsync()
        => (await dataStore.Get<PersistedCluster>("pefi", "clusters"))
            .Select(ToDomain)
            .ToArray();

    public async Task AddAsync(Cluster cluster)
        => await dataStore.Add("pefi", "clusters", ToPersistence(cluster));

    public async Task<Cluster?> UpdateAsync(string id, Cluster cluster)
    {
        var updated = await dataStore.Update(
            "pefi",
            "clusters",
            (PersistedCluster current) => current.Id == id,
            ToPersistence(cluster));
        return updated is null ? null : ToDomain(updated);
    }

    public async Task DeleteAsync(string id)
        => await dataStore.Delete<PersistedCluster>(
            "pefi",
            "clusters",
            current => current.Id == id);

    private static Cluster ToDomain(PersistedCluster cluster)
        => new(cluster.Id, cluster.ClusterId, cluster.Destinations);

    private static PersistedCluster ToPersistence(Cluster cluster)
        => new()
        {
            Id = cluster.Id,
            ClusterId = cluster.ClusterId,
            Destinations = cluster.Destinations
        };
}

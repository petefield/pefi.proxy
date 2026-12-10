using PeFi.Proxy.Domain.Models;

namespace PeFi.Proxy.Application.Abstractions;

public interface IClusterRepository
{
    Task<IReadOnlyList<Cluster>> GetAllAsync();
    Task AddAsync(Cluster cluster);
    Task<Cluster?> UpdateAsync(string id, Cluster cluster);
}

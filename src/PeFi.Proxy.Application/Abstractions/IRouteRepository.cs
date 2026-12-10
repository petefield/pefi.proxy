using PeFi.Proxy.Domain.Models;

namespace PeFi.Proxy.Application.Abstractions;

public interface IRouteRepository
{
    Task<IReadOnlyList<Route>> GetAllAsync();
    Task AddAsync(Route route);
    Task<Route?> UpdateAsync(string id, Route route);
}

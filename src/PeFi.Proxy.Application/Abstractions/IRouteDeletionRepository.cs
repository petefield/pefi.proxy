namespace PeFi.Proxy.Application.Abstractions;

public interface IRouteDeletionRepository
{
    Task DeleteAsync(string id);
}

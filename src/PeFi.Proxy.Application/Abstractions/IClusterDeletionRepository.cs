namespace PeFi.Proxy.Application.Abstractions;

public interface IClusterDeletionRepository
{
    Task DeleteAsync(string id);
}

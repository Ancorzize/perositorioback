namespace PortafolioApi.Services;

public interface IPortfolioContextService
{
    Task<string> GetContextAsync(CancellationToken cancellationToken = default);
    void InvalidateCache();
}

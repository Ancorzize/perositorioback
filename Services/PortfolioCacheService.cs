using Microsoft.Extensions.Caching.Memory;

namespace PortafolioApi.Services;

public class PortfolioCacheService : IPortfolioCacheService
{
    private static readonly TimeSpan DefaultDuration = TimeSpan.FromHours(12);
    private readonly IMemoryCache _cache;

    public PortfolioCacheService(IMemoryCache cache)
    {
        _cache = cache;
    }

    public async Task<T> GetOrCreateAsync<T>(string key, Func<Task<T>> factory, TimeSpan? duration = null)
    {
        if (_cache.TryGetValue(key, out T? cached) && cached is not null)
        {
            return cached;
        }

        var value = await factory();

        _cache.Set(key, value, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = duration ?? DefaultDuration
        });

        return value;
    }

    public void InvalidateAll()
    {
        foreach (var key in PortfolioCacheKeys.All)
        {
            _cache.Remove(key);
        }
    }
}

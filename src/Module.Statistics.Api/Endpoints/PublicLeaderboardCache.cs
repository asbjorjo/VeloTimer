using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Statistics.Service;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Reuse window for all-time public leaderboards (Hall of Fame, all-time info-screen leaderboards and lap
/// totals). They change slowly and lap totals read every valid lap, while info screens poll them. New results
/// appear when an entry expires; definition edits and profile name or visibility changes evict entries at
/// once (<see cref="StatisticsCacheTags.ConfigurationDefinitions"/>, <see cref="StatisticsCacheTags.PublicLeaderboards"/>).
/// <see cref="SecondsSetting"/> = 0 disables reuse. Cached values must be flat classes with settable
/// properties (the module cache serializer cannot read nested objects in positional records).
/// </summary>
internal static class PublicLeaderboardCache
{
    internal const string SecondsSetting = "Statistics:PublicLeaderboardCacheSeconds";
    private const int DefaultSeconds = 300;

    /// <summary>Reuse window for public totals over a window that runs up to now (today); 0 disables reuse.</summary>
    internal const string LiveSecondsSetting = "Statistics:PublicLiveTotalsCacheSeconds";
    private const int DefaultLiveSeconds = 15;

    internal static Task<T> GetOrComputeAsync<T>(HybridCache cache, IConfiguration configuration, string key,
        Func<CancellationToken, Task<T>> compute, CancellationToken cancellationToken) =>
        GetOrComputeAsync(cache, configuration.GetValue(SecondsSetting, DefaultSeconds), key, compute, cancellationToken);

    /// <summary>
    /// A short reuse for totals over a window that runs up to now (Today and windowed info screens), so a
    /// page polled by many viewers costs one grouped pass per <see cref="LiveSecondsSetting"/>.
    /// </summary>
    internal static Task<T> GetOrComputeLiveAsync<T>(HybridCache cache, IConfiguration configuration, string key,
        Func<CancellationToken, Task<T>> compute, CancellationToken cancellationToken) =>
        GetOrComputeAsync(cache, configuration.GetValue(LiveSecondsSetting, DefaultLiveSeconds), "live:" + key, compute, cancellationToken);

    private static async Task<T> GetOrComputeAsync<T>(HybridCache cache, int seconds, string key,
        Func<CancellationToken, Task<T>> compute, CancellationToken cancellationToken)
    {
        if (seconds <= 0) return await compute(cancellationToken);
        return await cache.GetOrCreateAsync(
            $"velotime:statistics:public-leaderboards:v1:{key}",
            token => new ValueTask<T>(compute(token)),
            new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromSeconds(seconds),
                LocalCacheExpiration = TimeSpan.FromSeconds(Math.Min(seconds, 60))
            },
            [StatisticsCacheTags.ConfigurationDefinitions, StatisticsCacheTags.PublicLeaderboards],
            cancellationToken);
    }
}

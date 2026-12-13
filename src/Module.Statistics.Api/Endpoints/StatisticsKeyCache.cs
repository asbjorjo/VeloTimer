using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Facility and item UUIDs to the integer keys stored on entries, cached in memory. A key is an identity value that
/// never changes for its UUID, so only found keys are cached (a missing facility or item is looked up again), with a
/// sliding hour so a deleted row does not linger. Polled public reads (info screens, results pages) then skip the
/// lookups and give PostgreSQL constant keys.
/// </summary>
internal sealed class StatisticsKeyCache(IMemoryCache cache)
{
    private static readonly MemoryCacheEntryOptions Lifetime = new() { SlidingExpiration = TimeSpan.FromHours(1) };

    public Task<short?> FacilityKeyAsync(StatisticsDbContext storage, Guid facilityId, CancellationToken cancellationToken) =>
        GetAsync(("statistics-facility-key", facilityId), () => storage.Set<StatisticsFacility>().AsNoTracking()
            .Where(f => f.Id == facilityId).Select(f => (short?)f.Key).FirstOrDefaultAsync(cancellationToken));

    public Task<int?> ItemKeyAsync(StatisticsDbContext storage, Guid itemId, CancellationToken cancellationToken) =>
        GetAsync(("statistics-item-key", itemId), () => storage.Set<StatisticsItem>().AsNoTracking()
            .Where(i => i.Id == itemId).Select(i => (int?)i.Key).FirstOrDefaultAsync(cancellationToken));

    private async Task<T?> GetAsync<T>((string Kind, Guid Id) key, Func<Task<T?>> load) where T : struct
    {
        if (cache.TryGetValue(key, out T found)) return found;
        var loaded = await load();
        if (loaded is { } value) cache.Set(key, value, Lifetime);
        return loaded;
    }
}

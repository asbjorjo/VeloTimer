using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;

namespace VeloTime.Module.Displays.Content;

/// <summary>
/// Best-effort "last seen" per display, kept in the shared cache only (no database writes). A replica writes at most
/// once per <see cref="WriteInterval"/> per display, so many screens polling one display cost few cache writes.
/// Failures are logged and ignored.
/// </summary>
public sealed class DisplayLastSeen(HybridCache cache, TimeProvider clock, ILogger<DisplayLastSeen> logger)
{
    public static readonly TimeSpan WriteInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> written = new();

    public static string Key(Guid displayId) => $"velotime:displays:last-seen:v1:{displayId:D}";

    private static readonly HybridCacheEntryOptions WriteOptions = new()
    {
        Expiration = Retention,
        LocalCacheExpiration = WriteInterval
    };

    /// <summary>Reads never create an entry.</summary>
    private static readonly HybridCacheEntryOptions ReadOptions = new()
    {
        Expiration = Retention,
        LocalCacheExpiration = WriteInterval,
        Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite
    };

    public async Task RecordAsync(Guid displayId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        if (written.TryGetValue(displayId, out var last) && now - last < WriteInterval && now >= last) return;
        written[displayId] = now;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            await cache.SetAsync(Key(displayId), now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), WriteOptions,
                cancellationToken: timeout.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug(e, "Recording last seen for display {DisplayId} failed.", displayId);
        }
    }

    public async Task<DateTimeOffset?> GetAsync(Guid displayId, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            var text = await cache.GetOrCreateAsync<string?>(Key(displayId), _ => ValueTask.FromResult<string?>(null), ReadOptions,
                cancellationToken: timeout.Token);
            return DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var seen)
                ? seen
                : null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug(e, "Reading last seen for display {DisplayId} failed.", displayId);
            return null;
        }
    }

    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset?>> GetManyAsync(IEnumerable<Guid> displayIds, CancellationToken ct = default)
    {
        var ids = displayIds.Distinct().ToArray();
        var values = await Task.WhenAll(ids.Select(id => GetAsync(id, ct)));
        return ids.Zip(values).ToDictionary(pair => pair.First, pair => pair.Second);
    }
}

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Facilities.Interface;
using Contracts = VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Facilities.Client;

/// <summary>
/// Reads the facility visibility snapshot from Facilities and caches it under the shared key that Facilities evicts
/// after every subscription change (docs/facility-subscription-plan.md "Checking it"). Failures are not cached, so
/// the next read retries. While Facilities cannot be reached or answers slower than <see cref="FallbackAfter"/>, the
/// last snapshot this process read is used; with none, the read waits and a failure reaches the caller, which fails closed.
/// </summary>
public sealed class FacilityVisibility(IFacilitiesClient facilities, HybridCache cache, FacilityVisibilityLastKnown lastKnown)
    : Contracts.IFacilityVisibility
{
    private static readonly HybridCacheEntryOptions Options = new()
    {
        Expiration = FacilitySubscriptionCacheKeys.Lifetime,
        LocalCacheExpiration = FacilitySubscriptionCacheKeys.Lifetime,
    };

    /// <summary>
    /// How long a read waits for Facilities when this process already has a snapshot to fall back on. Without the
    /// bound a slow Facilities held every caller for the client's whole resilience budget (30 s), so public reads
    /// (info screens, Statistics' facility gate) timed out instead of using the last snapshot.
    /// </summary>
    public static readonly TimeSpan FallbackAfter = TimeSpan.FromSeconds(2);

    public async Task<Contracts.FacilityVisibilitySnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (lastKnown.Snapshot is not null) bounded.CancelAfter(FallbackAfter);
        try
        {
            var snapshot = await cache.GetOrCreateAsync(FacilitySubscriptionCacheKeys.Visibility, facilities,
                static async (client, token) => ToContract(await client.GetFacilityVisibilityAsync(token)), Options,
                cancellationToken: bounded.Token);
            lastKnown.Snapshot = snapshot;
            return snapshot;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested && lastKnown.Snapshot is { } previous)
        {
            return previous;
        }
    }

    private static Contracts.FacilityVisibilitySnapshot ToContract(FacilityVisibilitySnapshot? snapshot) => new()
    {
        Facilities = (snapshot?.Facilities ?? []).Where(entry => entry is not null).Select(entry => new Contracts.FacilityVisibilityEntry
        {
            FacilityId = entry.FacilityId,
            Website = entry.Website,
            Displays = entry.Displays,
            WebsiteUntilUtc = entry.WebsiteUntilUtc,
            DisplaysUntilUtc = entry.DisplaysUntilUtc,
            LiveTimingOff = entry.LiveTimingOff,
            OfficialFromUtc = entry.OfficialFromUtc,
            TimeZone = entry.TimeZone,
        }).ToList(),
    };
}

/// <summary>The last visibility snapshot this process read, kept for when Facilities cannot be reached.</summary>
public sealed class FacilityVisibilityLastKnown
{
    private volatile Contracts.FacilityVisibilitySnapshot? _snapshot;

    public Contracts.FacilityVisibilitySnapshot? Snapshot { get => _snapshot; set => _snapshot = value; }
}

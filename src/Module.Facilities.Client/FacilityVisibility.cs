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
/// the next read retries; callers decide whether to fail closed.
/// </summary>
public sealed class FacilityVisibility(IFacilitiesClient facilities, HybridCache cache) : Contracts.IFacilityVisibility
{
    private static readonly HybridCacheEntryOptions Options = new()
    {
        Expiration = FacilitySubscriptionCacheKeys.Lifetime,
        LocalCacheExpiration = FacilitySubscriptionCacheKeys.Lifetime,
    };

    public async Task<Contracts.FacilityVisibilitySnapshot> GetAsync(CancellationToken cancellationToken = default) =>
        await cache.GetOrCreateAsync(FacilitySubscriptionCacheKeys.Visibility, facilities,
            static async (client, token) => ToContract(await client.GetFacilityVisibilityAsync(token)), Options,
            cancellationToken: cancellationToken);

    private static Contracts.FacilityVisibilitySnapshot ToContract(FacilityVisibilitySnapshot? snapshot) => new()
    {
        Facilities = (snapshot?.Facilities ?? []).Where(entry => entry is not null).Select(entry => new Contracts.FacilityVisibilityEntry
        {
            FacilityId = entry.FacilityId,
            Website = entry.Website,
            Displays = entry.Displays,
            WebsiteUntilUtc = entry.WebsiteUntilUtc,
            DisplaysUntilUtc = entry.DisplaysUntilUtc,
        }).ToList(),
    };
}

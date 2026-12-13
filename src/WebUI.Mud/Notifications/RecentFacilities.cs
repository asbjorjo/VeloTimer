using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.WebUI.Mud.Notifications;

/// <summary>
/// The facilities where the signed-in rider rode lately (Statistics <c>GET /me/recent-facilities</c>), whose notices
/// they see (issue #213). Cached per sign-in session like the preferences, so the notification poll does not ask
/// Statistics every time.
/// </summary>
public sealed class RecentFacilities(WebUiCache cache)
{
    private const string Kind = "recent-facilities";

    public async Task<Guid[]> GetAsync(CancellationToken cancellationToken) =>
        await cache.GetPreferenceAsync(
            Kind,
            async (IStatisticsClient statistics, CancellationToken token) =>
                (await statistics.GetOwnRecentFacilitiesAsync(token)).FacilityIds.ToArray(),
            cancellationToken);
}

using System.Net;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Composes the admin Overview for one facility from the module services, each with the caller's own permissions and
/// a time limit (<see cref="SectionTimeout"/>). Sections the caller may not read are skipped without a call; a failed
/// or slow one comes back null and is named in <see cref="FacilityOverviewView.FailedSections"/>.
/// </summary>
public sealed class FacilityOverviewService(
    WebUiCache cache,
    IInfrastructureAdministrationService infrastructure,
    ILoopHealthAdministrationService loopHealth,
    IDisplaysAdministrationService displays,
    INotificationsService notices,
    ITranspondersSeenService transpondersSeen,
    IDernyTransponderService dernies,
    IAccessAdministrationService accessAdministration,
    IFacilityActivityService activity,
    TimeProvider? time = null) : IFacilityOverviewService
{
    internal static readonly TimeSpan SectionTimeout = TimeSpan.FromSeconds(5);

    public async Task<FacilityOverviewView> GetAsync(Guid facilityId, CancellationToken cancellationToken = default)
    {
        var access = FacilityAccess.For(await cache.RequirePolicyPrincipalAsync(AccessPolicies.FacilityOverview, cancellationToken));
        if (!AccessPermissions.FacilityScoped.Any(permission => access.OnFacility(permission, facilityId)))
            throw new HttpRequestException("The caller holds no permission on this facility.", null, HttpStatusCode.Forbidden);
        var now = (time ?? TimeProvider.System).GetUtcNow();
        bool On(string permission) => access.OnFacility(permission, facilityId);
        var canTiming = On(AccessPermissions.TimingView) || On(AccessPermissions.TimingManage);
        var canManage = On(AccessPermissions.FacilityManage);
        var canActivity = canTiming || canManage;
        var canDisplays = On(AccessPermissions.DisplaysManage);
        var failed = new List<string>();

        async Task<T?> Section<T>(string name, bool allowed, Func<CancellationToken, Task<T>> read) where T : class
        {
            if (!allowed) return null;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(SectionTimeout);
            try { return await read(limit.Token); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                lock (failed) failed.Add(name);
                return null;
            }
        }

        var visibility = Section("subscription", canManage || canDisplays, token => infrastructure.GetFacilityVisibilityAsync(token));
        var sports = Section("sport", canManage, token => infrastructure.GetFacilitySportsAsync(facilityId, token));
        var derny = Section("dernies", canManage, token => dernies.ListAsync(facilityId, token));
        var seen = Section("transpondersSeen", On(AccessPermissions.TranspondersView), token => transpondersSeen.ListAsync(facilityId, 7, token));
        var screens = Section("displays", canDisplays, token => displays.ListAsync(facilityId, token));
        var active = Section("notices", On(AccessPermissions.NotificationsManage), token => notices.AdministrationAsync(token));
        var grants = Section("grants", On(AccessPermissions.AccessManage),
            token => accessAdministration.ListGrantsAsync(AccessObjectTypes.Facility, facilityId, false, token));
        var invites = Section("invites", On(AccessPermissions.AccessManage),
            token => accessAdministration.ListInvitesAsync(AccessObjectTypes.Facility, facilityId, token));
        var timing = Section("timing", canTiming, token => loopHealth.GetOverviewAsync(token, facilityId));
        var statistics = Section("attention", canActivity, token => activity.GetAttentionAsync(facilityId, token));
        await Task.WhenAll(visibility, sports, derny, seen, screens, active, grants, invites, timing, statistics);

        // The assignment in force now; an open start (the seeded default) has no "since".
        var sportSince = sports.Result?
            .Where(sport => (sport.ValidFromUtc is null || sport.ValidFromUtc <= now) && (sport.ValidToUtc is null || sport.ValidToUtc > now))
            .Select(sport => sport.ValidFromUtc).FirstOrDefault();
        bool? Feature(string feature) => visibility.Result?.IsVisible(facilityId, feature, now);
        var screenList = screens.Result?.OrderBy(display => display.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var activeNotices = active.Result?
            .Where(notice => notice.FacilityId == facilityId && notice.StartsAtUtc <= now && (notice.EndsAtUtc is null || notice.EndsAtUtc > now))
            .OrderBy(notice => notice.EndsAtUtc ?? DateTimeOffset.MaxValue).ToList();
        var attention = FacilityAttention.Evaluate(timing.Result, statistics.Result, screenList?.Count, Feature(FacilityFeatures.Displays), now);

        return new FacilityOverviewView(facilityId, now, sportSince, Feature(FacilityFeatures.Website), Feature(FacilityFeatures.Displays),
            derny.Result?.Count, seen.Result?.Count, screenList, activeNotices, grants.Result?.Count, invites.Result?.Count,
            attention, failed.Order(StringComparer.Ordinal).ToList());
    }
}

using VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Notifications;

/// <summary>
/// Reads the active list for the BFF and for server-side rendering. Signed-in callers use their access token;
/// anonymous callers, and signed-in callers whose token the API rejects, get the anonymous list.
/// Facility notices (issue #213): the list holds global notices plus notices about the page's facility and, for a
/// signed-in rider, their home facility and the facilities where they rode in the last 30 days. Facility notices are
/// labelled with the facility's name here.
/// </summary>
public sealed class NotificationListReader(
    INotificationsClient userClient,
    IHttpClientFactory httpClients,
    ILogger<NotificationListReader> logger,
    IServiceProvider services)
{
    public const string AnonymousClientName = "notifications-anonymous";

    public async Task<ActiveNotificationsDTO> ReadAsync(bool signedIn, CancellationToken cancellationToken, Guid? pageFacilityId = null)
    {
        var facilities = new List<Guid>();
        if (pageFacilityId is { } page && page != Guid.Empty) facilities.Add(page);
        if (signedIn)
        {
            if (await HomeFacilityAsync(cancellationToken) is { } home && !facilities.Contains(home)) facilities.Add(home);
            foreach (var recent in await RecentFacilitiesAsync(cancellationToken))
                if (!facilities.Contains(recent) && facilities.Count < NotificationLimits.MaximumFacilities) facilities.Add(recent);
        }
        ActiveNotificationsDTO? list = null;
        if (signedIn)
        {
            try { list = await userClient.GetActiveNotificationsAsync(facilities, cancellationToken); }
            catch (ApiException exception) when (exception.StatusCode is 401 or 403)
            {
                logger.LogInformation("Notifications rejected the user token ({Status}); showing the anonymous list.", exception.StatusCode);
            }
        }
        list ??= await Anonymous().GetActiveNotificationsAsync(facilities, cancellationToken);
        return await LabelAsync(list, cancellationToken);
    }

    public INotificationsClient Anonymous() => new NotificationsClient(httpClients.CreateClient(AnonymousClientName));

    /// <summary>The rider's home facility; null when unset or when Profiles cannot say (notices then stay global).</summary>
    private async Task<Guid?> HomeFacilityAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<IHomeFacilityService>() is not { } homes) return null;
        try { return await homes.GetAsync(cancellationToken); }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(exception, "The home facility could not be read for notifications.");
            return null;
        }
    }

    /// <summary>Where the rider rode lately; empty when Statistics cannot say.</summary>
    private async Task<IReadOnlyList<Guid>> RecentFacilitiesAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<RecentFacilities>() is not { } recent) return [];
        try { return await recent.GetAsync(cancellationToken); }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(exception, "Recent facilities could not be read for notifications.");
            return [];
        }
    }

    /// <summary>Names the facility of each facility notice from the cached facility list; unknown names stay null.</summary>
    private async Task<ActiveNotificationsDTO> LabelAsync(ActiveNotificationsDTO list, CancellationToken cancellationToken)
    {
        if (!list.Items.Any(item => item.FacilityId is not null) || services.GetService<IFacilityService>() is not { } facilities) return list;
        Dictionary<Guid, string> names;
        try { names = (await facilities.GetFacilitiesAsync(cancellationToken)).GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.First().Name); }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(exception, "Facility names could not be read for notifications.");
            return list;
        }
        return list with
        {
            Items = list.Items.Select(item => item.FacilityId is { } id && names.TryGetValue(id, out var name) ? item with { FacilityName = name } : item)
                .ToArray()
        };
    }
}

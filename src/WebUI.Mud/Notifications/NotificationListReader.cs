using VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Notifications;

/// <summary>
/// Reads the active list for the BFF and for server-side rendering. Signed-in callers use their access token;
/// anonymous callers, and signed-in callers whose token the API rejects, get the anonymous list.
/// </summary>
public sealed class NotificationListReader(
    INotificationsClient userClient,
    IHttpClientFactory httpClients,
    ILogger<NotificationListReader> logger)
{
    public const string AnonymousClientName = "notifications-anonymous";

    public async Task<ActiveNotificationsDTO> ReadAsync(bool signedIn, CancellationToken cancellationToken)
    {
        if (signedIn)
        {
            try { return await userClient.GetActiveNotificationsAsync(cancellationToken); }
            catch (ApiException exception) when (exception.StatusCode is 401 or 403)
            {
                logger.LogInformation("Notifications rejected the user token ({Status}); showing the anonymous list.", exception.StatusCode);
            }
        }
        return await Anonymous().GetActiveNotificationsAsync(cancellationToken);
    }

    public INotificationsClient Anonymous() => new NotificationsClient(httpClients.CreateClient(AnonymousClientName));
}

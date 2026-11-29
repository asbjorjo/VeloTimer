using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public interface INotificationsService
{
    Task<NotificationUiSnapshot> ActiveAsync(CancellationToken ct);
    Task<IReadOnlyList<NotificationAdministrationDTO>> AdministrationAsync(CancellationToken ct);
    Task HideAsync(Guid id, NotificationHideOption option, CancellationToken ct);
    Task UnhideAsync(Guid id, CancellationToken ct);
    Task<NotificationAdministrationDTO> GetAsync(Guid id, CancellationToken ct);
    Task<NotificationAdministrationDTO> CreateAsync(CreateNotificationRequest request, CancellationToken ct);
    Task<NotificationAdministrationDTO> UpdateAsync(Guid id, UpdateNotificationRequest request, CancellationToken ct);
    Task<NotificationAdministrationDTO> EndAsync(Guid id, long version, CancellationToken ct);
}

public sealed record NotificationUiSnapshot(ActiveNotificationsDTO Snapshot, bool Authenticated, bool HasSession = false);

public sealed class NotificationUiException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public string ResourceKey => Status switch
    {
        401 => "SignInRequired",
        403 => "NoPermission",
        404 => "NotificationsNotAvailable",
        409 when Code == "notifications.version_conflict" => "NotificationsVersionConflict",
        400 => "NotificationsInvalidRequest",
        _ => "NotificationsFailed"
    };
}

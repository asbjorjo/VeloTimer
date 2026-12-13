using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Reader and admin access to notices. Reader calls never show errors; callers log and retry.</summary>
public interface INotificationsService
{
    /// <summary>
    /// The active list, or <see cref="NotificationsRead.NotModified"/> when <paramref name="etag"/> still matches: global
    /// notices, the notices of <paramref name="facilityId"/> (the page's facility) and of a signed-in rider's home facility.
    /// </summary>
    Task<NotificationsRead> ActiveAsync(string? etag, CancellationToken ct, Guid? facilityId = null);
    /// <summary>Idempotent. Hiding a notice that ended or vanished succeeds.</summary>
    Task HideAsync(Guid id, NotificationHideOption option, CancellationToken ct);
    /// <summary>"Show again". Idempotent.</summary>
    Task UnhideAsync(Guid id, CancellationToken ct);

    Task<IReadOnlyList<NotificationAdministrationDTO>> AdministrationAsync(CancellationToken ct);
    Task<NotificationAdministrationDTO> GetAsync(Guid id, CancellationToken ct);
    Task<NotificationAdministrationDTO> CreateAsync(CreateNotificationRequest request, CancellationToken ct);
    Task<NotificationAdministrationDTO> UpdateAsync(Guid id, UpdateNotificationRequest request, CancellationToken ct);
    Task<NotificationAdministrationDTO> EndAsync(Guid id, long version, CancellationToken ct);
}

/// <param name="List">Null when the list is unchanged since the given ETag.</param>
/// <param name="IncludesBrowserHides">
/// False when the reader cannot see the browser's hide cookies (an interactive server circuit); the state then keeps
/// the hides it already knows for those notices.
/// </param>
public sealed record NotificationsRead(ActiveNotificationsDTO? List, string? ETag, bool IncludesBrowserHides = true)
{
    public bool NotModified => List is null;
}

/// <summary>An admin request the server rejected; <see cref="Errors"/> holds field-keyed validation codes.</summary>
public sealed class NotificationUiException(int status, string code, IReadOnlyDictionary<string, string[]>? errors = null) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors ?? new Dictionary<string, string[]>();
    public string ResourceKey => Status switch
    {
        401 => "SignInRequired",
        403 => "NoPermission",
        404 => "NotificationsNotAvailable",
        409 when Code == NotificationErrorCodes.VersionConflict => "NotificationsVersionConflict",
        400 => "NotificationsInvalidRequest",
        _ => "NotificationsFailed"
    };
}

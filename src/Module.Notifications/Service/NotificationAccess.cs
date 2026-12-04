using VeloTime.Module.Notifications.Interface;

namespace VeloTime.Module.Notifications.Service;

/// <summary>
/// Who may author which notices (<c>notifications.manage</c>). Null <see cref="Facilities"/> means the platform: every
/// notice, global and user notices included. Otherwise only notices about the listed facilities, addressed to everyone,
/// signed-in users or a facility role. The API builds it from the caller's Access snapshot.
/// </summary>
public sealed record NotificationAccess(IReadOnlyList<Guid>? Facilities)
{
    public static NotificationAccess Platform { get; } = new((IReadOnlyList<Guid>?)null);

    public bool IsPlatform => Facilities is null;

    public bool CanManage(Guid? facilityId) =>
        Facilities is null || (facilityId is { } id && Facilities.Contains(id));

    /// <summary>Throws 403 unless the caller manages notices about <paramref name="facilityId"/> (null = global).</summary>
    public void Require(Guid? facilityId, NotificationAudienceKind? audience = null)
    {
        if (!CanManage(facilityId)) throw Forbidden();
        // A message to one named person is a platform matter.
        if (audience == NotificationAudienceKind.User && !IsPlatform) throw Forbidden();
    }

    public static NotificationException Forbidden() => new(403, NotificationErrorCodes.Forbidden);
}

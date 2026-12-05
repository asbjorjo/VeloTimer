using System.Security.Claims;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Notifications.Service;

namespace VeloTime.Module.Notifications.Api.Identity;

/// <summary>
/// Builds the reader from the validated Keycloak token. Null means anonymous. Roles are the Access catalogue roles the
/// caller's grants amount to (<see cref="AccessRoles.HeldBy"/>); Keycloak realm roles are not app roles any more.
/// </summary>
public static class NotificationReaderAccessor
{
    public static async Task<NotificationReader?> ReaderAsync(this ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct)
    {
        if (user.Identity?.IsAuthenticated != true) return null;
        var issuer = user.FindFirst("iss")?.Value;
        var subject = user.FindFirst("sub")?.Value;
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject)) return null;
        var snapshot = await access.GetAsync(user, ct);
        return new(issuer, subject, AccessRoles.HeldBy(snapshot), FacilityRoles(snapshot));
    }

    /// <summary>The facility roles held on each facility: every permission of the role granted on that facility.</summary>
    public static IReadOnlyCollection<(string Role, Guid FacilityId)> FacilityRoles(AccessSnapshotDTO snapshot)
    {
        var held = new HashSet<(string, Guid)>();
        var facilities = snapshot.Permissions.Where(entry => entry.ObjectType == AccessObjectTypes.Facility && entry.ObjectId is not null)
            .GroupBy(entry => entry.ObjectId!.Value, entry => entry.Permission);
        foreach (var facility in facilities)
        foreach (var role in AccessRoles.All.Where(role => role.ObjectType == AccessObjectTypes.Facility))
            if (role.Permissions.All(facility.Contains)) held.Add((role.Name, facility.Key));
        return held;
    }

    /// <summary>The notices the caller may author, from <c>notifications.manage</c> on the platform or on facilities.</summary>
    public static async Task<NotificationAccess> ManagerAsync(this ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct)
    {
        var snapshot = await access.GetAsync(user, ct);
        return new(snapshot.ObjectsWith(AccessPermissions.NotificationsManage, AccessObjectTypes.Facility));
    }
}

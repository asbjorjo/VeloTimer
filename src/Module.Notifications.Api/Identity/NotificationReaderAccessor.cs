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
        return new(issuer, subject, AccessRoles.HeldBy(snapshot));
    }
}

using Microsoft.AspNetCore.Components.Authorization;
using VeloTime.Module.Access.Client;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Directory = VeloTime.WebUI.KeycloakAdmin;
using ProblemDetails = VeloTime.Module.Access.Client.ProblemDetails;

namespace VeloTime.WebUI.Mud.Access;

/// <summary>
/// Server rendering and the BFF: the Access API with the user's token. Holder names come from Statistics profile names
/// (when the caller may resolve them); a grant by email looks the account up in Keycloak by exact email.
/// </summary>
public sealed class ServerAccessAdministrationService(
    IAccessClient access,
    IStatisticsClient statistics,
    Directory.IKeycloakAdminClient keycloak,
    IHttpContextAccessor httpContextAccessor,
    AuthenticationStateProvider authenticationStateProvider,
    ILogger<ServerAccessAdministrationService> logger) : IAccessAdministrationService
{
    public async Task<IReadOnlyList<AccessGrantView>> ListGrantsAsync(string objectType, Guid? objectId, bool includeRevoked, CancellationToken ct)
    {
        var grants = (await Call(() => access.ListAccessGrantsAsync(objectType, objectId, false, includeRevoked, ct))).ToList();
        var names = await NamesAsync(grants.Select(g => g.UserId), ct);
        return grants.Select(g => new AccessGrantView(g, names.GetValueOrDefault(g.UserId))).ToList();
    }

    public async Task<IReadOnlyList<AccessInviteDTO>> ListInvitesAsync(string objectType, Guid? objectId, CancellationToken ct) =>
        (await Call(() => access.ListAccessInvitesAsync(objectType, objectId, ct))).ToList();

    public Task<AccessInviteCreatedDTO> CreateInviteAsync(CreateAccessInviteRequest request, CancellationToken ct) =>
        Call(() => access.CreateAccessInviteAsync(request, ct));

    public Task RevokeInviteAsync(Guid id, CancellationToken ct) => Call(() => access.RevokeAccessInviteAsync(id, ct));

    public async Task<AccessGrantView> GrantByEmailAsync(GrantAccessByEmailRequest request, CancellationToken ct)
    {
        var email = request.Email?.Trim() ?? "";
        if (email.Length is < 3 or > 254 || !email.Contains('@')) throw new AccessUiException(400, AccessUiCodes.UserNotFound);
        ICollection<Directory.UserRepresentation> accounts;
        try
        {
            accounts = await keycloak.UsersAll3Async(briefRepresentation: true, createdAfter: null, createdBefore: null,
                email: email, emailVerified: null, enabled: null, exact: true, first: 0, firstName: null, idpAlias: null,
                idpUserId: null, lastName: null, max: 2, q: null, search: null, username: null, realm: "velotime", cancellationToken: ct);
        }
        catch (Directory.ApiException exception)
        {
            throw new AccessUiException(exception.StatusCode is 401 or 403 ? 403 : 503, AccessUiCodes.RequestFailed);
        }
        catch (HttpRequestException)
        {
            throw new AccessUiException(503, AccessUiCodes.RequestFailed);
        }
        var matches = accounts?.Where(a => string.Equals(a.Email, email, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
        if (matches.Count != 1 || !Guid.TryParse(matches[0].Id, out var userId) || userId == Guid.Empty)
            throw new AccessUiException(404, AccessUiCodes.UserNotFound);
        var grant = await Call(() => access.CreateAccessGrantAsync(
            new CreateAccessGrantRequest(userId, request.Role, request.ObjectType, request.ObjectId, request.ExpiresAt, SubjectName(matches[0])), ct));
        var names = await NamesAsync([userId], ct);
        return new AccessGrantView(grant, names.GetValueOrDefault(userId));
    }

    public Task RevokeGrantAsync(Guid id, CancellationToken ct) => Call(() => access.RevokeAccessGrantAsync(id, ct));

    public async Task<IReadOnlyList<AccessAuditView>> ListAuditAsync(string objectType, Guid? objectId, CancellationToken ct)
    {
        var events = (await Call(() => access.ListAccessAuditAsync(objectType, objectId, AccessAuditLimits.DefaultLimit, ct))).ToList();
        var people = events.Select(e => e.ActorId).Concat(events.Where(e => e.SubjectUserId is not null).Select(e => e.SubjectUserId!.Value));
        var names = await NamesAsync(people, ct);
        // Holder names recorded on grants in this history also name the same people when they act (an admin who granted).
        var recorded = events.Where(e => e.SubjectUserId is not null && !string.IsNullOrWhiteSpace(e.SubjectName))
            .GroupBy(e => e.SubjectUserId!.Value).ToDictionary(g => g.Key, g => g.First().SubjectName!);
        string? Name(Guid? id, string? own = null) => id is not { } user || user == Guid.Empty ? null
            : names.GetValueOrDefault(user) ?? (string.IsNullOrWhiteSpace(own) ? null : own) ?? recorded.GetValueOrDefault(user);
        return events.Select(e => new AccessAuditView(e, Name(e.ActorId), Name(e.SubjectUserId, e.SubjectName))).ToList();
    }

    public async Task<IReadOnlyList<AccessGrantDTO>> MyGrantsAsync(CancellationToken ct) =>
        (await Call(() => access.ListAccessGrantsAsync(null, null, true, false, ct))).ToList();

    public Task<AccessInvitePreviewDTO> PreviewInviteAsync(string token, CancellationToken ct) =>
        Call(() => access.PreviewAccessInviteAsync(new AccessInviteTokenRequest(token), ct));

    public Task<AccessGrantDTO> AcceptInviteAsync(string token, CancellationToken ct) =>
        Call(() => access.AcceptAccessInviteAsync(new AccessInviteTokenRequest(token), ct));

    public async Task<IReadOnlyList<AccessGrantDTO>> MyCoachesAsync(CancellationToken ct)
    {
        var self = await SelfAsync();
        var now = DateTimeOffset.UtcNow;
        return (await Call(() => access.ListAccessGrantsAsync(AccessObjectTypes.Rider, self, false, false, ct)))
            .Where(g => g.Role == AccessRoles.Coach && g.ObjectType == AccessObjectTypes.Rider && g.ObjectId == self && CoachAccess.IsLive(g, now))
            .OrderByDescending(g => g.GrantedAt).ToList();
    }

    public async Task<IReadOnlyList<AccessInviteDTO>> MyCoachInvitesAsync(CancellationToken ct)
    {
        var self = await SelfAsync();
        var now = DateTimeOffset.UtcNow;
        return (await Call(() => access.ListAccessInvitesAsync(AccessObjectTypes.Rider, self, ct)))
            .Where(i => i.Role == AccessRoles.Coach && i.ObjectType == AccessObjectTypes.Rider && i.ObjectId == self && CoachAccess.IsOpen(i, now))
            .OrderByDescending(i => i.CreatedAt).ToList();
    }

    public async Task<AccessInviteCreatedDTO> CreateCoachInviteAsync(CreateCoachInviteRequest request, CancellationToken ct)
    {
        var self = await SelfAsync();
        return await Call(() => access.CreateAccessInviteAsync(
            new CreateAccessInviteRequest(AccessRoles.Coach, AccessObjectTypes.Rider, self, request?.GrantExpiresAt), ct));
    }

    public async Task RevokeCoachAsync(Guid grantId, CancellationToken ct)
    {
        // Only the caller's own coaches: this route never revokes a facility or platform grant.
        if ((await MyCoachesAsync(ct)).All(g => g.Id != grantId)) throw new AccessUiException(404, AccessProblemCodes.GrantNotFound);
        await Call(() => access.RevokeAccessGrantAsync(grantId, ct));
    }

    public async Task RevokeCoachInviteAsync(Guid inviteId, CancellationToken ct)
    {
        if ((await MyCoachInvitesAsync(ct)).All(i => i.Id != inviteId)) throw new AccessUiException(404, AccessProblemCodes.InviteNotFound);
        await Call(() => access.RevokeAccessInviteAsync(inviteId, ct));
    }

    public async Task<IReadOnlyList<AccessAuditView>> MyCoachHistoryAsync(CancellationToken ct)
    {
        // Always rider/{the caller}: Access lets the rider read their own object's history without Access.Admin.
        var self = await SelfAsync();
        return (await ListAuditAsync(AccessObjectTypes.Rider, self, ct))
            .Where(view => view.Event.ObjectType == AccessObjectTypes.Rider && view.Event.ObjectId == self).ToList();
    }

    /// <summary>The Keycloak account's display name for the grant: first and last name, else the username (at most 200 characters).</summary>
    internal static string? SubjectName(Directory.UserRepresentation account)
    {
        var name = string.Join(' ', new[] { account.FirstName, account.LastName }.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));
        if (string.IsNullOrWhiteSpace(name)) name = account.Username?.Trim() ?? "";
        return name.Length == 0 ? null : name.Length > AccessGrantLimits.SubjectNameMaxLength ? name[..AccessGrantLimits.SubjectNameMaxLength] : name;
    }

    /// <summary>The signed-in user's id (<c>sub</c>, else the name identifier); 403 without one.</summary>
    private async Task<Guid> SelfAsync()
    {
        var user = httpContextAccessor.HttpContext?.User is { Identity.IsAuthenticated: true } current
            ? current : (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        return user.Identity?.IsAuthenticated == true &&
               Guid.TryParse(user.FindFirst("sub")?.Value ?? user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) && id != Guid.Empty
            ? id : throw new AccessUiException(403, AccessProblemCodes.Forbidden);
    }

    /// <summary>Profile names for holders; empty when the caller may not resolve profiles or Statistics is unavailable.</summary>
    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string>();
        // ResolveOwnerProfiles takes at most 100 ids per request.
        foreach (var ids in userIds.Where(id => id != Guid.Empty).Distinct().Chunk(100))
        {
            try
            {
                var profiles = await statistics.ResolveOwnerProfilesAsync(new ResolveOwnerProfilesRequest { UserIds = ids }, ct);
                foreach (var profile in profiles ?? [])
                    if (profile is not null && ids.Contains(profile.UserId) && !string.IsNullOrWhiteSpace(profile.ProfileName))
                        names.TryAdd(profile.UserId, profile.ProfileName);
            }
            catch (Exception exception) when (exception is VeloTime.Module.Statistics.Client.ApiException or HttpRequestException)
            {
                logger.LogDebug(exception, "Holder names unavailable.");
                return names;
            }
        }
        return names;
    }

    internal static async Task<T> Call<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (VeloTime.Module.Access.Client.ApiException<ProblemDetails> exception)
        {
            throw new AccessUiException(exception.StatusCode, exception.Result.Code ?? Fallback(exception.StatusCode));
        }
        catch (VeloTime.Module.Access.Client.ApiException exception)
        {
            throw new AccessUiException(exception.StatusCode is >= 400 and <= 599 ? exception.StatusCode : 503, Fallback(exception.StatusCode));
        }
        catch (HttpRequestException)
        {
            throw new AccessUiException(503, AccessUiCodes.RequestFailed);
        }
    }

    private static string Fallback(int status) => status switch
    {
        401 => AccessUiCodes.AuthenticationRequired,
        403 => AccessProblemCodes.Forbidden,
        _ => AccessUiCodes.RequestFailed
    };
}

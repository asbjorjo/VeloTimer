using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using VeloTime.Module.Access.Client;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using Directory = VeloTime.WebUI.KeycloakAdmin;
using ProblemDetails = VeloTime.Module.Access.Client.ProblemDetails;

namespace VeloTime.WebUI.Mud.Access;

/// <summary>
/// Server rendering and the BFF: the Access API with the user's token. Holder names come from Statistics profile names
/// (when the caller may resolve them). Direct grants look the account up in Keycloak (by id from the user search, or
/// by exact email for coaches) through the WebUI's user directory service account.
/// </summary>
public sealed class ServerAccessAdministrationService(
    IAccessClient access,
    IStatisticsClient statistics,
    Directory.IKeycloakAdminClient keycloak,
    IHttpContextAccessor httpContextAccessor,
    AuthenticationStateProvider authenticationStateProvider,
    IAuthorizationService authorization,
    ILogger<ServerAccessAdministrationService> logger) : IAccessAdministrationService
{
    private const int UserSearchPageSize = 10;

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

    public async Task<AccessGrantView> GrantAsync(GrantAccessRequest request, CancellationToken ct)
    {
        if (request.UserId == Guid.Empty) throw new AccessUiException(404, AccessUiCodes.UserNotFound);
        // The account must exist; its name is recorded on the grant. Access decides whether the caller may grant.
        var account = await Directory(() => FindAccountAsync(request.UserId, ct)) ?? throw new AccessUiException(404, AccessUiCodes.UserNotFound);
        var grant = await Call(() => access.CreateAccessGrantAsync(
            new CreateAccessGrantRequest(request.UserId, request.Role, request.ObjectType, request.ObjectId, request.ExpiresAt, SubjectName(account)), ct));
        var names = await NamesAsync([request.UserId], ct);
        return new AccessGrantView(grant, names.GetValueOrDefault(request.UserId));
    }

    public async Task<AccessGrantDTO> CoachRiderAsync(CoachRiderRequest request, CancellationToken ct)
    {
        var self = await SelfAsync();
        if (request.RiderId == Guid.Empty) throw new AccessUiException(404, AccessUiCodes.UserNotFound);
        if (request.RiderId == self) throw new AccessUiException(400, AccessUiCodes.CoachIsSelf);
        // The rider must be an enabled account; the admin's own name is recorded on the grant for the rider's coach list.
        _ = await Directory(() => FindAccountAsync(request.RiderId, ct)) ?? throw new AccessUiException(404, AccessUiCodes.UserNotFound);
        var me = await Directory(() => FindAccountAsync(self, ct));
        // Access allows this for platform admins only (AccessService.IsAdminSelfCoach).
        return await Call(() => access.CreateAccessGrantAsync(
            new CreateAccessGrantRequest(self, AccessRoles.Coach, AccessObjectTypes.Rider, request.RiderId, request.ExpiresAt,
                me is null ? null : SubjectName(me)), ct));
    }

    public async Task<TransponderOwnerPage> SearchUsersAsync(string query, int offset, CancellationToken ct)
    {
        // The Access API never sees this lookup, so the caller's right to manage access is checked here.
        if (!(await authorization.AuthorizeAsync(await UserAsync(), null, AccessPolicies.Access)).Succeeded)
            throw new AccessUiException(403, AccessProblemCodes.Forbidden);
        query = query?.Trim() ?? "";
        if (query.Length is < 2 or > 100 || offset is < 0 or > 10_000) throw new AccessUiException(400, AccessUiCodes.RequestFailed);
        var accounts = await Directory(() => keycloak.UsersAll3Async(briefRepresentation: true, createdAfter: null, createdBefore: null,
            email: null, emailVerified: null, enabled: true, exact: false, first: offset, firstName: null, idpAlias: null, idpUserId: null,
            lastName: null, max: UserSearchPageSize + 1, q: null, search: query, username: null, realm: "velotime", cancellationToken: ct));
        var found = (accounts ?? []).Take(UserSearchPageSize)
            .Select(a => (Account: a, Id: Guid.TryParse(a.Id, out var id) ? id : Guid.Empty))
            .Where(a => a.Id != Guid.Empty).ToList();
        // Profile names when the caller may resolve them (platform admins); otherwise the directory names alone.
        var names = await NamesAsync(found.Select(a => a.Id), ct);
        var users = found.Select(a => new TransponderOwnerView(a.Id, names.GetValueOrDefault(a.Id), a.Account.FirstName, a.Account.LastName, true))
            .OrderBy(u => u.ProfileName ?? $"{u.FirstName} {u.LastName}", StringComparer.CurrentCultureIgnoreCase).ToList();
        return new TransponderOwnerPage(users, null, accounts?.Count > UserSearchPageSize ? offset + UserSearchPageSize : null);
    }

    public async Task<AccessGrantDTO> AddCoachByEmailAsync(AddCoachByEmailRequest request, CancellationToken ct)
    {
        var self = await SelfAsync();
        var account = await FindByEmailAsync(request?.Email, ct);
        var userId = Guid.Parse(account.Id!);
        if (userId == self) throw new AccessUiException(400, AccessUiCodes.CoachIsSelf);
        return await Call(() => access.CreateAccessGrantAsync(
            new CreateAccessGrantRequest(userId, AccessRoles.Coach, AccessObjectTypes.Rider, self, request!.GrantExpiresAt, SubjectName(account)), ct));
    }

    /// <summary>The one enabled account with exactly this email; 404 <c>access.user_not_found</c> otherwise.</summary>
    private async Task<Directory.UserRepresentation> FindByEmailAsync(string? email, CancellationToken ct)
    {
        email = email?.Trim() ?? "";
        if (email.Length is < 3 or > 254 || !email.Contains('@')) throw new AccessUiException(400, AccessUiCodes.UserNotFound);
        var accounts = await Directory(() => keycloak.UsersAll3Async(briefRepresentation: true, createdAfter: null, createdBefore: null,
            email: email, emailVerified: null, enabled: null, exact: true, first: 0, firstName: null, idpAlias: null,
            idpUserId: null, lastName: null, max: 2, q: null, search: null, username: null, realm: "velotime", cancellationToken: ct));
        var matches = accounts?.Where(a => string.Equals(a.Email, email, StringComparison.OrdinalIgnoreCase) && a.Enabled).ToList() ?? [];
        if (matches.Count != 1 || !Guid.TryParse(matches[0].Id, out var userId) || userId == Guid.Empty)
            throw new AccessUiException(404, AccessUiCodes.UserNotFound);
        return matches[0];
    }

    private async Task<Directory.UserRepresentation?> FindAccountAsync(Guid id, CancellationToken ct)
    {
        try
        {
            var account = await keycloak.UsersGET2Async(false, "velotime", id.ToString(), ct);
            return account is not null && Guid.TryParse(account.Id, out var found) && found == id && account.Enabled ? account : null;
        }
        catch (Directory.ApiException exception) when (exception.StatusCode == 404) { return null; }
    }

    /// <summary>Runs a user directory call; directory failures become 403 (not allowed) or 503.</summary>
    private static async Task<T> Directory<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (Directory.ApiException exception)
        {
            throw new AccessUiException(exception.StatusCode is 401 or 403 ? 403 : 503, AccessUiCodes.RequestFailed);
        }
        catch (HttpRequestException)
        {
            throw new AccessUiException(503, AccessUiCodes.RequestFailed);
        }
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
            .Where(view => view.Event.ObjectType == AccessObjectTypes.Rider && view.Event.ObjectId == self
                           && !AccessAuditKinds.IsTokenEvent(view.Event.Kind)).ToList();
    }

    public async Task<IReadOnlyList<PersonalTokenDTO>> MyTokensAsync(CancellationToken ct) =>
        (await Call(() => access.ListMyPersonalTokensAsync(ct))).ToList();

    public Task<PersonalTokenCreatedDTO> CreateTokenAsync(CreatePersonalTokenRequest request, CancellationToken ct) =>
        Call(() => access.CreateMyPersonalTokenAsync(request, ct));

    public Task RevokeTokenAsync(Guid tokenId, CancellationToken ct) => Call(() => access.RevokeMyPersonalTokenAsync(tokenId, ct));

    /// <summary>The Keycloak account's display name for the grant: first and last name, else the username (at most 200 characters).</summary>
    internal static string? SubjectName(Directory.UserRepresentation account)
    {
        var name = string.Join(' ', new[] { account.FirstName, account.LastName }.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));
        if (string.IsNullOrWhiteSpace(name)) name = account.Username?.Trim() ?? "";
        return name.Length == 0 ? null : name.Length > AccessGrantLimits.SubjectNameMaxLength ? name[..AccessGrantLimits.SubjectNameMaxLength] : name;
    }

    /// <summary>The signed-in user's id (<c>sub</c>, else the name identifier); 403 without one.</summary>
    private async Task<System.Security.Claims.ClaimsPrincipal> UserAsync() =>
        httpContextAccessor.HttpContext?.User is { Identity.IsAuthenticated: true } current
            ? current : (await authenticationStateProvider.GetAuthenticationStateAsync()).User;

    private async Task<Guid> SelfAsync()
    {
        var user = await UserAsync();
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

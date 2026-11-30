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
            new CreateAccessGrantRequest(userId, request.Role, request.ObjectType, request.ObjectId, request.ExpiresAt), ct));
        var names = await NamesAsync([userId], ct);
        return new AccessGrantView(grant, names.GetValueOrDefault(userId));
    }

    public Task RevokeGrantAsync(Guid id, CancellationToken ct) => Call(() => access.RevokeAccessGrantAsync(id, ct));

    public async Task<IReadOnlyList<AccessGrantDTO>> MyGrantsAsync(CancellationToken ct) =>
        (await Call(() => access.ListAccessGrantsAsync(null, null, true, false, ct))).ToList();

    public Task<AccessInvitePreviewDTO> PreviewInviteAsync(string token, CancellationToken ct) =>
        Call(() => access.PreviewAccessInviteAsync(new AccessInviteTokenRequest(token), ct));

    public Task<AccessGrantDTO> AcceptInviteAsync(string token, CancellationToken ct) =>
        Call(() => access.AcceptAccessInviteAsync(new AccessInviteTokenRequest(token), ct));

    /// <summary>Profile names for holders; empty when the caller may not resolve profiles or Statistics is unavailable.</summary>
    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().Take(100).ToArray();
        if (ids.Length == 0) return [];
        try
        {
            var profiles = await statistics.ResolveOwnerProfilesAsync(new ResolveOwnerProfilesRequest { UserIds = ids }, ct);
            return profiles?.Where(p => ids.Contains(p.UserId)).GroupBy(p => p.UserId)
                .ToDictionary(g => g.Key, g => g.First().ProfileName) ?? [];
        }
        catch (Exception exception) when (exception is VeloTime.Module.Statistics.Client.ApiException or HttpRequestException)
        {
            logger.LogDebug(exception, "Holder names unavailable.");
            return [];
        }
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

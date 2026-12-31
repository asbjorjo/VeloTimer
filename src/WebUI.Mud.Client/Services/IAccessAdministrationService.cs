using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>A grant with the holder's display name (their Statistics profile name, when one is visible).</summary>
public sealed record AccessGrantView(AccessGrantDTO Grant, string? DisplayName);

/// <summary>
/// One access change on an object (api/access-contract.md "Audit") with display names for the people in it:
/// <paramref name="ActorName"/> for <see cref="AccessAuditEventDTO.ActorId"/> and <paramref name="SubjectDisplayName"/> for
/// <see cref="AccessAuditEventDTO.SubjectUserId"/>. Each is the person's Statistics profile name when the caller may
/// resolve it, else a holder name recorded on a grant in the same history, else null. Never an email.
/// </summary>
public sealed record AccessAuditView(AccessAuditEventDTO Event, string? ActorName, string? SubjectDisplayName);

/// <summary>
/// Grants a role directly to an existing account, picked with <see cref="IAccessAdministrationService.SearchUsersAsync"/>
/// (managers of the object; docs/access-control-plan.md decision 3).
/// </summary>
public sealed record GrantAccessRequest(Guid UserId, string Role, string ObjectType, Guid? ObjectId, DateTimeOffset? ExpiresAt = null);

/// <summary>
/// A platform admin makes themselves coach of <paramref name="RiderId"/> without the rider's invite (for testing); the
/// grant ends at <paramref name="ExpiresAt"/> when given. The rider sees it among their coaches and can remove it.
/// </summary>
public sealed record CoachRiderRequest(Guid RiderId, DateTimeOffset? ExpiresAt = null);

/// <summary>Adds the account with exactly this email as a coach on the caller's own rider object; <paramref name="GrantExpiresAt"/> optionally ends it.</summary>
public sealed record AddCoachByEmailRequest(string Email, DateTimeOffset? GrantExpiresAt = null);

/// <summary>
/// Access management (docs/access-control-plan.md). Server rendering calls the Access API directly; WebAssembly goes
/// through the WebUI BFF routes under <c>/api/admin/access</c> and <c>/api/access</c>. Failures throw
/// <see cref="AccessUiException"/>.
/// </summary>
public interface IAccessAdministrationService
{
    Task<IReadOnlyList<AccessGrantView>> ListGrantsAsync(string objectType, Guid? objectId, bool includeRevoked, CancellationToken ct);
    Task<IReadOnlyList<AccessInviteDTO>> ListInvitesAsync(string objectType, Guid? objectId, CancellationToken ct);
    Task<AccessInviteCreatedDTO> CreateInviteAsync(CreateAccessInviteRequest request, CancellationToken ct);
    Task RevokeInviteAsync(Guid id, CancellationToken ct);
    /// <summary>Grants a role to an existing account; the account's name is recorded on the grant.</summary>
    Task<AccessGrantView> GrantAsync(GrantAccessRequest request, CancellationToken ct);
    /// <summary>Makes the signed-in platform admin coach of a rider, with no invite (403 for anyone else).</summary>
    Task<AccessGrantDTO> CoachRiderAsync(CoachRiderRequest request, CancellationToken ct);
    /// <summary>
    /// Accounts matching <paramref name="query"/> (2 to 100 characters; name, username or email) for the grant form, at
    /// most 10 per page. Callers must manage access somewhere. Results carry names only, never emails.
    /// </summary>
    Task<TransponderOwnerPage> SearchUsersAsync(string query, int offset, CancellationToken ct);
    Task RevokeGrantAsync(Guid id, CancellationToken ct);
    /// <summary>The access changes on one object, newest first (at most 100); the caller must manage the object.</summary>
    Task<IReadOnlyList<AccessAuditView>> ListAuditAsync(string objectType, Guid? objectId, CancellationToken ct);
    /// <summary>The caller's own live grants.</summary>
    Task<IReadOnlyList<AccessGrantDTO>> MyGrantsAsync(CancellationToken ct);
    Task<AccessInvitePreviewDTO> PreviewInviteAsync(string token, CancellationToken ct);
    Task<AccessGrantDTO> AcceptInviteAsync(string token, CancellationToken ct);

    // Coach access for the signed-in rider (api/access-contract.md "Coach access (phase 3)"): grants and invites of the
    // coach role on rider/{the caller}. Leaving as a coach uses RevokeGrantAsync on one of MyGrantsAsync.

    /// <summary>The caller's live coaches, newest first.</summary>
    Task<IReadOnlyList<AccessGrantDTO>> MyCoachesAsync(CancellationToken ct);
    /// <summary>The caller's open coach invites, newest first.</summary>
    Task<IReadOnlyList<AccessInviteDTO>> MyCoachInvitesAsync(CancellationToken ct);
    Task<AccessInviteCreatedDTO> CreateCoachInviteAsync(CreateCoachInviteRequest request, CancellationToken ct);
    /// <summary>Adds an existing account as the caller's coach by exact email; 404 <c>access.user_not_found</c> when none matches.</summary>
    Task<AccessGrantDTO> AddCoachByEmailAsync(AddCoachByEmailRequest request, CancellationToken ct);
    /// <summary>Removes one of the caller's coaches; 404 for any other grant.</summary>
    Task RevokeCoachAsync(Guid grantId, CancellationToken ct);
    /// <summary>Withdraws one of the caller's open coach invites; 404 for any other invite.</summary>
    Task RevokeCoachInviteAsync(Guid inviteId, CancellationToken ct);
    /// <summary>The access changes on the caller's own rider object (coach history), newest first (at most 100).</summary>
    Task<IReadOnlyList<AccessAuditView>> MyCoachHistoryAsync(CancellationToken ct);

    // Personal access tokens for apps and scripts (api/access-contract.md "Personal access tokens").

    /// <summary>The caller's personal access tokens, newest first, revoked ones included.</summary>
    Task<IReadOnlyList<PersonalTokenDTO>> MyTokensAsync(CancellationToken ct);
    /// <summary>Creates a token; its value is in the answer only.</summary>
    Task<PersonalTokenCreatedDTO> CreateTokenAsync(CreatePersonalTokenRequest request, CancellationToken ct);
    Task RevokeTokenAsync(Guid tokenId, CancellationToken ct);
}

/// <summary>A coach invite on the caller's own rider object; <paramref name="GrantExpiresAt"/> optionally ends the coach access (decision 6).</summary>
public sealed record CreateCoachInviteRequest(DateTimeOffset? GrantExpiresAt = null);

/// <summary>Which grants and invites are coach access, shared by the BFF and the Account page.</summary>
public static class CoachAccess
{
    public static bool IsLive(AccessGrantDTO grant, DateTimeOffset now) => grant.RevokedAt is null && (grant.ExpiresAt is not { } ends || ends > now);

    public static bool IsOpen(AccessInviteDTO invite, DateTimeOffset now) => invite.AcceptedAt is null && invite.RevokedAt is null && invite.ExpiresAt > now;

    /// <summary>A live coach grant the caller holds on a rider ("Riders I coach").</summary>
    public static bool IsCoaching(AccessGrantDTO grant, DateTimeOffset now) =>
        grant.Role == AccessRoles.Coach && grant.ObjectType == AccessObjectTypes.Rider &&
        grant.ObjectId is not null && IsLive(grant, now);
}

/// <summary>Codes the WebUI adds to the Access API's <see cref="AccessProblemCodes"/>.</summary>
public static class AccessUiCodes
{
    public const string RequestFailed = "access.request_failed";
    public const string AuthenticationRequired = "access.authentication_required";
    public const string UserNotFound = "access.user_not_found";
    public const string CoachIsSelf = "access.coach_is_self";
}

public sealed class AccessUiException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    /// <summary>A resource key for a message about this failure.</summary>
    public string ResourceKey => Code switch
    {
        AccessProblemCodes.LastFacilityAdmin => "AccessLastFacilityAdmin",
        AccessProblemCodes.AlreadyGranted => "AccessAlreadyGranted",
        AccessProblemCodes.InviteNotFound => "AccessInviteNotFound",
        AccessProblemCodes.InviteUnavailable => "AccessInviteUnavailable",
        AccessUiCodes.UserNotFound => "AccessUserNotFound",
        AccessUiCodes.CoachIsSelf => "CoachIsSelf",
        AccessProblemCodes.TokenLimit => "TokenLimitReached",
        AccessProblemCodes.TokenNotFound => "TokenNotFound",
        AccessProblemCodes.TeamNotFound => "RidingTeamNotFound",
        AccessProblemCodes.TeamName => "RidingTeamNameInvalid",
        AccessProblemCodes.TeamFull => "RidingTeamFull",
        AccessProblemCodes.TeamLimit => "RidingTeamLimit",
        AccessProblemCodes.LastTeamManager => "RidingTeamLastManager",
        _ => Status switch
        {
            401 => "SignInRequired",
            403 => "NoPermission",
            400 => "AccessInvalidRequest",
            _ => "AccessRequestFailed"
        }
    };
}

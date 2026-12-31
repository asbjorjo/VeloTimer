namespace VeloTime.Module.Access.Interface.Data;

/// <summary>Field limits for grants.</summary>
public static class AccessGrantLimits
{
    /// <summary>The longest stored holder display name; longer token names are cut to this length.</summary>
    public const int SubjectNameMaxLength = 200;
}

/// <summary>
/// A live or revoked grant of one role to one user on one object. <paramref name="SubjectName"/> is the holder's display
/// name recorded when the grant was made (null for older grants or when none was known).
/// </summary>
public sealed record AccessGrantDTO(
    Guid Id,
    Guid UserId,
    string Role,
    string ObjectType,
    Guid? ObjectId,
    Guid GrantedBy,
    DateTimeOffset GrantedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    Guid? RevokedBy,
    string? SubjectName = null);

/// <summary>
/// Grants a role directly to a known user id (managers of the object; the WebUI resolves the user by search or exact email first).
/// <paramref name="SubjectName"/> is the account's display name to record on the grant (at most 200 characters).
/// </summary>
public sealed record CreateAccessGrantRequest(Guid UserId, string Role, string ObjectType, Guid? ObjectId, DateTimeOffset? ExpiresAt = null,
    string? SubjectName = null);

/// <summary>An invite as listed for the people who manage the object; the token itself is shown only once, on creation.</summary>
public sealed record AccessInviteDTO(
    Guid Id,
    string Role,
    string ObjectType,
    Guid? ObjectId,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? GrantExpiresAt,
    Guid? AcceptedBy,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? RevokedAt);

/// <summary>Creates a single-use invite valid for seven days; <paramref name="GrantExpiresAt"/> optionally ends the grant it creates.</summary>
public sealed record CreateAccessInviteRequest(string Role, string ObjectType, Guid? ObjectId, DateTimeOffset? GrantExpiresAt = null);

/// <summary>The created invite and its secret token, returned once.</summary>
public sealed record AccessInviteCreatedDTO(AccessInviteDTO Invite, string Token);

/// <summary>What an invite offers, shown before the invitee accepts. <paramref name="Status"/> is one of <see cref="AccessInviteStatuses"/>.</summary>
public sealed record AccessInvitePreviewDTO(string Role, string ObjectType, Guid? ObjectId, DateTimeOffset ExpiresAt, string Status);

public sealed record AccessInviteTokenRequest(string Token);

public static class AccessInviteStatuses
{
    public const string Open = "open";
    public const string Accepted = "accepted";
    public const string Expired = "expired";
    public const string Revoked = "revoked";
}

/// <summary>Problem detail codes returned by the Access API.</summary>
public static class AccessProblemCodes
{
    public const string UnknownRole = "unknown_role";
    public const string ScopeMismatch = "scope_mismatch";
    public const string Forbidden = "forbidden";
    public const string LastFacilityAdmin = "last_facility_admin";
    public const string InviteNotFound = "invite_not_found";
    public const string InviteUnavailable = "invite_unavailable";
    public const string AlreadyGranted = "already_granted";
    public const string GrantNotFound = "grant_not_found";
    public const string TokenNotFound = "token_not_found";
    public const string TokenLimit = "token_limit";
    public const string InvalidToken = "invalid_token";
    public const string TeamNotFound = "team_not_found";
    public const string TeamName = "team_name";
    public const string TeamFull = "team_full";
    public const string TeamLimit = "team_limit";
    /// <summary>The only manager can't leave or stop managing while others are in the team.</summary>
    public const string LastTeamManager = "last_team_manager";
}

public static class AccessRoutes
{
    public const string MySnapshot = "/api/access/me/snapshot";
    public const string Grants = "/api/access/grants";
    public const string Grant = "/api/access/grants/{id:guid}";
    public const string Invites = "/api/access/invites";
    public const string Invite = "/api/access/invites/{id:guid}";
    public const string InvitePreview = "/api/access/invites/preview";
    public const string InviteAccept = "/api/access/invites/accept";
    public const string Audit = "/api/access/audit";
    /// <summary>The caller's personal access tokens (signed in with Keycloak; tokens cannot manage tokens).</summary>
    public const string MyPersonalTokens = "/api/access/me/tokens";
    public const string MyPersonalTokenById = "/api/access/me/tokens/{id:guid}";
    /// <summary>Called with a personal access token as the bearer: what the token stands for.</summary>
    public const string MyPersonalToken = "/api/access/me/token";
    /// <summary>Riding teams (docs/team-pursuit-plan.md).</summary>
    public const string Teams = "/api/access/teams";
    public const string Team = "/api/access/teams/{id:guid}";
    public const string TeamLink = "/api/access/teams/{id:guid}/links/{role}";
    /// <summary>The caller's own choice, so no user id.</summary>
    public const string TeamPower = "/api/access/teams/{id:guid}/power";
    public const string TeamPerson = "/api/access/teams/{id:guid}/people/{userId:guid}";
    public const string TeamInvitePreview = "/api/access/teams/invite/preview";
    public const string TeamInviteAccept = "/api/access/teams/invite/accept";
}

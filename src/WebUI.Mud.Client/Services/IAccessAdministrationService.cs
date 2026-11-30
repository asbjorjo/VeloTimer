using VeloTime.Module.Access.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>A grant with the holder's display name (their Statistics profile name, when one is visible).</summary>
public sealed record AccessGrantView(AccessGrantDTO Grant, string? DisplayName);

/// <summary>Grants a role to the account with exactly this email (platform admins; docs/access-control-plan.md decision 3).</summary>
public sealed record GrantAccessByEmailRequest(string Email, string Role, string ObjectType, Guid? ObjectId, DateTimeOffset? ExpiresAt = null);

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
    Task<AccessGrantView> GrantByEmailAsync(GrantAccessByEmailRequest request, CancellationToken ct);
    Task RevokeGrantAsync(Guid id, CancellationToken ct);
    /// <summary>The caller's own live grants.</summary>
    Task<IReadOnlyList<AccessGrantDTO>> MyGrantsAsync(CancellationToken ct);
    Task<AccessInvitePreviewDTO> PreviewInviteAsync(string token, CancellationToken ct);
    Task<AccessGrantDTO> AcceptInviteAsync(string token, CancellationToken ct);
}

/// <summary>Codes the WebUI adds to the Access API's <see cref="AccessProblemCodes"/>.</summary>
public static class AccessUiCodes
{
    public const string RequestFailed = "access.request_failed";
    public const string AuthenticationRequired = "access.authentication_required";
    public const string UserNotFound = "access.user_not_found";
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
        _ => Status switch
        {
            401 => "SignInRequired",
            403 => "NoPermission",
            400 => "AccessInvalidRequest",
            _ => "AccessRequestFailed"
        }
    };
}

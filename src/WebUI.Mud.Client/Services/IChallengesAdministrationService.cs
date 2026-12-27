using VeloTime.Module.Challenges.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The Challenges admin API (api/challenges-contract.md) for the pages under <c>/admin/challenges</c>. Refusals throw
/// <see cref="ChallengeUiException"/> in both render modes.
/// </summary>
public interface IChallengesAdministrationService
{
    Task<IReadOnlyList<ChallengeSummaryDTO>> ListAsync(CancellationToken ct);
    Task<ChallengeAdministrationDTO> GetAsync(Guid id, CancellationToken ct);
    Task<ChallengeAdministrationDTO> CreateAsync(ChallengeDraftDTO draft, CancellationToken ct);
    Task<ChallengeAdministrationDTO> UpdateAsync(Guid id, UpdateChallengeRequest request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<ChallengeAdministrationDTO> CopyAsync(Guid id, bool teams, CancellationToken ct);
    Task<ChallengeAdministrationDTO> ActAsync(Guid id, ChallengeAdminAction action, ChallengeActionRequest request, CancellationToken ct);
    Task<ChallengeStandingsDTO> GetStandingsAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<ChallengeTrophyDTO>> ListTrophiesAsync(Guid id, CancellationToken ct);
    /// <summary>Platform admins only.</summary>
    Task WithdrawTrophyAsync(Guid id, Guid trophyId, WithdrawTrophyRequest request, CancellationToken ct);
    Task<IReadOnlyList<ChallengeHistoryEntryDTO>> GetHistoryAsync(Guid id, CancellationToken ct);

    Task<ChallengeTeamsAdministrationDTO> GetTeamsAsync(Guid id, CancellationToken ct);
    // Each change answers with the teams as they are then.
    Task<ChallengeTeamsAdministrationDTO> CreateTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct);
    Task<ChallengeTeamsAdministrationDTO> RenameTeamAsync(Guid id, Guid teamId, ChallengeTeamNameRequest request, CancellationToken ct);
    Task<ChallengeTeamsAdministrationDTO> RemoveTeamAsync(Guid id, Guid teamId, CancellationToken ct);
    Task<ChallengeTeamsAdministrationDTO> MoveRiderAsync(Guid id, Guid participantId, MoveChallengeRiderRequest request, CancellationToken ct);
}

/// <summary>The steps an admin takes a challenge through. Each is a route segment in lower case.</summary>
public enum ChallengeAdminAction { Publish, Cancel, Hold, Release, Finish, Archive, Restore }

/// <summary>Codes the WebUI adds to the Challenges API's <see cref="ChallengeErrorCodes"/>.</summary>
public static class ChallengeUiCodes
{
    public const string RequestFailed = "challenges.request_failed";
    public const string AuthenticationRequired = "challenges.authentication_required";

    public static string ForStatus(int status) => status switch
    {
        401 => AuthenticationRequired,
        403 => ChallengeErrorCodes.Forbidden,
        404 => ChallengeErrorCodes.NotFound,
        _ => RequestFailed
    };
}

/// <summary>A Challenges request the server refused, with the field paths and codes of a validation problem.</summary>
public sealed class ChallengeUiException(int status, string code, IReadOnlyDictionary<string, string[]>? errors = null) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors ?? new Dictionary<string, string[]>();

    public bool IsVersionConflict => Code == ChallengeErrorCodes.VersionConflict;

    /// <summary>A resource key for a general message about this failure.</summary>
    public string ResourceKey => (Status, Code) switch
    {
        (401, _) => "SignInRequired",
        (403, _) => "NoPermission",
        (404, _) => "ChallengesNotFound",
        (_, ChallengeErrorCodes.VersionConflict) => "ChallengesVersionConflict",
        (_, ChallengeErrorCodes.Locked) => "ChallengesLocked",
        (_, ChallengeErrorCodes.WrongState) => "ChallengesWrongState",
        (_, ChallengeErrorCodes.TeamsLocked) => "ChallengeTeamsLocked",
        (_, ChallengeErrorCodes.AlreadyInTeam) => "ChallengeAlreadyInTeam",
        (_, ChallengeErrorCodes.TeamFull) => "ChallengeTeamFull",
        (_, ChallengeErrorCodes.TooManyTeams) => "ChallengeTooManyTeams",
        (_, ChallengeErrorCodes.DependencyUnavailable) => "ChallengesDependencyUnavailable",
        (400, _) => "ChallengesFixFields",
        _ => "ChallengesRequestFailed"
    };
}

using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Challenges;

/// <summary>
/// Server rendering (prerender and interactive circuits) and the BFF: the Challenges admin API with the user's token.
/// Generated-client failures become <see cref="ChallengeUiException"/>, so both render modes report them alike.
/// </summary>
public sealed class ServerChallengesAdministrationService(IChallengesClient client) : IChallengesAdministrationService
{
    public async Task<IReadOnlyList<ChallengeSummaryDTO>> ListAsync(CancellationToken ct) =>
        (await ChallengeCalls.Call(() => client.ListChallengesAsync(null, ct))).ToList();

    public Task<ChallengeAdministrationDTO> GetAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(() => client.GetChallengeAsync(id, ct));

    public Task<ChallengeAdministrationDTO> CreateAsync(ChallengeDraftDTO draft, CancellationToken ct) => ChallengeCalls.Call(() => client.CreateChallengeAsync(draft, ct));

    public Task<ChallengeAdministrationDTO> UpdateAsync(Guid id, UpdateChallengeRequest request, CancellationToken ct) =>
        ChallengeCalls.Call(() => client.UpdateChallengeAsync(id, request, ct));

    public Task DeleteAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(async () => { await client.DeleteChallengeAsync(id, ct); return true; });

    public Task<ChallengeAdministrationDTO> CopyAsync(Guid id, bool teams, CancellationToken ct) =>
        ChallengeCalls.Call(() => client.CopyChallengeAsync(id, teams, ct));

    public Task<ChallengeAdministrationDTO> ActAsync(Guid id, ChallengeAdminAction action, ChallengeActionRequest request, CancellationToken ct) =>
        ChallengeCalls.Call(() => action switch
        {
            ChallengeAdminAction.Publish => client.PublishChallengeAsync(id, request, ct),
            ChallengeAdminAction.Cancel => client.CancelChallengeAsync(id, request, ct),
            ChallengeAdminAction.Hold => client.HoldChallengeAsync(id, request, ct),
            ChallengeAdminAction.Release => client.ReleaseChallengeAsync(id, request, ct),
            ChallengeAdminAction.Finish => client.FinishChallengeAsync(id, request, ct),
            ChallengeAdminAction.Archive => client.ArchiveChallengeAsync(id, request, ct),
            ChallengeAdminAction.Restore => client.RestoreChallengeAsync(id, request, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        });

    public Task<ChallengeStandingsDTO> GetStandingsAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(() => client.GetChallengeStandingsAsync(id, ct));

    public async Task<IReadOnlyList<ChallengeTrophyDTO>> ListTrophiesAsync(Guid id, CancellationToken ct) =>
        (await ChallengeCalls.Call(() => client.ListChallengeTrophiesAsync(id, ct))).ToList();

    public Task WithdrawTrophyAsync(Guid id, Guid trophyId, WithdrawTrophyRequest request, CancellationToken ct) =>
        ChallengeCalls.Call(async () => { await client.WithdrawChallengeTrophyAsync(id, trophyId, request, ct); return true; });

    public async Task<IReadOnlyList<ChallengeHistoryEntryDTO>> GetHistoryAsync(Guid id, CancellationToken ct) =>
        (await ChallengeCalls.Call(() => client.GetChallengeHistoryAsync(id, ct))).ToList();

    public Task<ChallengeTeamsAdministrationDTO> GetTeamsAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(() => client.ListChallengeTeamsAsync(id, ct));

    public Task<ChallengeTeamsAdministrationDTO> CreateTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct) =>
        ChallengeCalls.Call(() => client.CreateChallengeTeamAsync(id, request, ct));

    public Task<ChallengeTeamsAdministrationDTO> RenameTeamAsync(Guid id, Guid teamId, ChallengeTeamNameRequest request, CancellationToken ct) =>
        ChallengeCalls.Call(() => client.RenameChallengeTeamAsync(id, teamId, request, ct));

    public Task<ChallengeTeamsAdministrationDTO> RemoveTeamAsync(Guid id, Guid teamId, CancellationToken ct) =>
        ChallengeCalls.Call(() => client.RemoveChallengeTeamAsync(id, teamId, ct));

    public Task<ChallengeTeamsAdministrationDTO> MoveRiderAsync(Guid id, Guid participantId, MoveChallengeRiderRequest request, CancellationToken ct) =>
        ChallengeCalls.Call(() => client.MoveChallengeRiderAsync(id, participantId, request, ct));
}

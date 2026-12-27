using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Challenges;

/// <summary>Server rendering and the BFF: the riders' Challenges API with the user's token.</summary>
public sealed class ServerChallengesService(IChallengesClient client) : IChallengesService
{
    public async Task<IReadOnlyList<RiderChallengeDTO>> ListAsync(CancellationToken ct) =>
        (await ChallengeCalls.Call(() => client.BrowseChallengesAsync(null, ct))).ToList();

    public async Task<IReadOnlyList<RiderChallengeDTO>> ListTakingPartAsync(Guid? riderId, CancellationToken ct) =>
        (await ChallengeCalls.Call(() => riderId is { } rider ? client.ListRiderChallengesAsync(rider, ct) : client.ListOwnChallengesAsync(ct))).ToList();

    public async Task<IReadOnlyList<RiderTrophyDTO>> ListTrophiesAsync(Guid? riderId, CancellationToken ct) =>
        (await ChallengeCalls.Call(() => riderId is { } rider ? client.ListRiderTrophiesAsync(rider, ct) : client.ListOwnTrophiesAsync(ct))).ToList();

    public Task<RiderChallengeDTO> GetAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(() => client.GetRiderChallengeAsync(id, ct));

    public Task<ChallengeRankingDTO> GetRankingAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(() => client.GetChallengeRankingAsync(id, ct));

    public Task<RiderChallengeDTO> JoinAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(() => client.JoinChallengeAsync(id, ct));

    public Task<RiderChallengeDTO> LeaveAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(() => client.LeaveChallengeAsync(id, ct));

    public Task<ChallengeTeamDTO> GetTeamAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(() => client.GetOwnTeamAsync(id, ct));

    public Task<ChallengeTeamDTO> CreateTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct) => ChallengeCalls.Call(() => client.CreateTeamAsync(id, request, ct));

    public Task<ChallengeTeamDTO> RenameTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct) => ChallengeCalls.Call(() => client.RenameTeamAsync(id, request, ct));

    public Task LeaveTeamAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(async () => { await client.LeaveTeamAsync(id, ct); return true; });

    public Task<ChallengeTeamInviteDTO> PreviewTeamAsync(Guid id, ChallengeTeamTokenRequest request, CancellationToken ct) => ChallengeCalls.Call(() => client.PreviewTeamAsync(id, request, ct));

    public Task<ChallengeTeamDTO> JoinTeamAsync(Guid id, ChallengeTeamTokenRequest request, CancellationToken ct) => ChallengeCalls.Call(() => client.JoinTeamAsync(id, request, ct));

    public Task<ChallengeTeamDTO> ReplaceTeamInviteAsync(Guid id, CancellationToken ct) => ChallengeCalls.Call(() => client.ReplaceTeamInviteAsync(id, ct));

    public Task<ChallengeTeamDTO> RemoveTeamMemberAsync(Guid id, Guid memberId, CancellationToken ct) => ChallengeCalls.Call(() => client.RemoveTeamMemberAsync(id, memberId, ct));
}

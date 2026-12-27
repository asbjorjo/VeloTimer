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
}

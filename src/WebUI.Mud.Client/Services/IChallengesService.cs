using VeloTime.Module.Challenges.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// Challenges for riders (api/challenges-contract.md): the pages under <c>/challenges</c>, the trophies and the cards on
/// the overview. <c>riderId</c> null is the signed-in rider, an id a rider they coach. Refusals throw
/// <see cref="ChallengeUiException"/> in both render modes.
/// </summary>
public interface IChallengesService
{
    /// <summary>Every challenge riders can see, the one that ends last first.</summary>
    Task<IReadOnlyList<RiderChallengeDTO>> ListAsync(CancellationToken ct);
    /// <summary>The challenges the rider takes part in that are not final, the one that ends first first.</summary>
    Task<IReadOnlyList<RiderChallengeDTO>> ListTakingPartAsync(Guid? riderId, CancellationToken ct);
    Task<IReadOnlyList<RiderTrophyDTO>> ListTrophiesAsync(Guid? riderId, CancellationToken ct);
    Task<RiderChallengeDTO> GetAsync(Guid id, CancellationToken ct);
    Task<ChallengeRankingDTO> GetRankingAsync(Guid id, CancellationToken ct);
    Task<RiderChallengeDTO> JoinAsync(Guid id, CancellationToken ct);
    Task<RiderChallengeDTO> LeaveAsync(Guid id, CancellationToken ct);

    /// <summary>The rider's own team; refused with 404 without one.</summary>
    Task<ChallengeTeamDTO> GetTeamAsync(Guid id, CancellationToken ct);
    /// <summary>Makes a team with the rider as captain, and joins the challenge.</summary>
    Task<ChallengeTeamDTO> CreateTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct);
    Task<ChallengeTeamDTO> RenameTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct);
    Task LeaveTeamAsync(Guid id, CancellationToken ct);
    /// <summary>The team an invite link leads to.</summary>
    Task<ChallengeTeamInviteDTO> PreviewTeamAsync(Guid id, ChallengeTeamTokenRequest request, CancellationToken ct);
    Task<ChallengeTeamDTO> JoinTeamAsync(Guid id, ChallengeTeamTokenRequest request, CancellationToken ct);
    Task<ChallengeTeamDTO> ReplaceTeamInviteAsync(Guid id, CancellationToken ct);
    Task<ChallengeTeamDTO> RemoveTeamMemberAsync(Guid id, Guid memberId, CancellationToken ct);
}

/// <summary>WebAssembly access to the BFF challenge routes on the shared HttpClient.</summary>
public sealed class ChallengesHttpService(HttpClient client) : IChallengesService
{
    internal const string Root = "api/challenges";
    private readonly ChallengesHttp http = new(client);

    public async Task<IReadOnlyList<RiderChallengeDTO>> ListAsync(CancellationToken ct) =>
        await http.Request<List<RiderChallengeDTO>>(HttpMethod.Get, Root, null, ct);

    public async Task<IReadOnlyList<RiderChallengeDTO>> ListTakingPartAsync(Guid? riderId, CancellationToken ct) =>
        await http.Request<List<RiderChallengeDTO>>(HttpMethod.Get, $"{Of(riderId)}/challenges", null, ct);

    public async Task<IReadOnlyList<RiderTrophyDTO>> ListTrophiesAsync(Guid? riderId, CancellationToken ct) =>
        await http.Request<List<RiderTrophyDTO>>(HttpMethod.Get, $"{Of(riderId)}/trophies", null, ct);

    public Task<RiderChallengeDTO> GetAsync(Guid id, CancellationToken ct) =>
        http.Request<RiderChallengeDTO>(HttpMethod.Get, $"{Root}/{id}", null, ct);

    public Task<ChallengeRankingDTO> GetRankingAsync(Guid id, CancellationToken ct) =>
        http.Request<ChallengeRankingDTO>(HttpMethod.Get, $"{Root}/{id}/ranking", null, ct);

    public Task<RiderChallengeDTO> JoinAsync(Guid id, CancellationToken ct) =>
        http.Request<RiderChallengeDTO>(HttpMethod.Put, $"{Root}/{id}/participation", null, ct);

    public Task<RiderChallengeDTO> LeaveAsync(Guid id, CancellationToken ct) =>
        http.Request<RiderChallengeDTO>(HttpMethod.Delete, $"{Root}/{id}/participation", null, ct);

    public Task<ChallengeTeamDTO> GetTeamAsync(Guid id, CancellationToken ct) => http.Request<ChallengeTeamDTO>(HttpMethod.Get, Team(id), null, ct);

    public Task<ChallengeTeamDTO> CreateTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct) =>
        http.Request<ChallengeTeamDTO>(HttpMethod.Post, Team(id), request, ct);

    public Task<ChallengeTeamDTO> RenameTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct) =>
        http.Request<ChallengeTeamDTO>(HttpMethod.Put, Team(id), request, ct);

    public async Task LeaveTeamAsync(Guid id, CancellationToken ct)
    {
        using var response = await http.Send(HttpMethod.Delete, Team(id), null, ct);
    }

    public Task<ChallengeTeamInviteDTO> PreviewTeamAsync(Guid id, ChallengeTeamTokenRequest request, CancellationToken ct) =>
        http.Request<ChallengeTeamInviteDTO>(HttpMethod.Post, $"{Team(id)}/preview", request, ct);

    public Task<ChallengeTeamDTO> JoinTeamAsync(Guid id, ChallengeTeamTokenRequest request, CancellationToken ct) =>
        http.Request<ChallengeTeamDTO>(HttpMethod.Post, $"{Team(id)}/join", request, ct);

    public Task<ChallengeTeamDTO> ReplaceTeamInviteAsync(Guid id, CancellationToken ct) =>
        http.Request<ChallengeTeamDTO>(HttpMethod.Post, $"{Team(id)}/invite", null, ct);

    public Task<ChallengeTeamDTO> RemoveTeamMemberAsync(Guid id, Guid memberId, CancellationToken ct) =>
        http.Request<ChallengeTeamDTO>(HttpMethod.Delete, $"{Team(id)}/members/{memberId}", null, ct);

    private static string Team(Guid id) => $"{Root}/{id}/team";
    private static string Of(Guid? riderId) => riderId is { } rider ? $"{Root}/riders/{rider}" : $"{Root}/me";
}

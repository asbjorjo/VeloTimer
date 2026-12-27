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

    private static string Of(Guid? riderId) => riderId is { } rider ? $"{Root}/riders/{rider}" : $"{Root}/me";
}

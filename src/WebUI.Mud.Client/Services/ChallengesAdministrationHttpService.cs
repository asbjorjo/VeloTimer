using VeloTime.Module.Challenges.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>WebAssembly access to the BFF challenge admin routes on the shared HttpClient.</summary>
public sealed class ChallengesAdministrationHttpService(HttpClient client) : IChallengesAdministrationService
{
    internal const string Root = "api/admin/challenges";
    private readonly ChallengesHttp http = new(client);

    public async Task<IReadOnlyList<ChallengeSummaryDTO>> ListAsync(CancellationToken ct) =>
        await http.Request<List<ChallengeSummaryDTO>>(HttpMethod.Get, Root, null, ct);

    public Task<ChallengeAdministrationDTO> GetAsync(Guid id, CancellationToken ct) =>
        http.Request<ChallengeAdministrationDTO>(HttpMethod.Get, $"{Root}/{id}", null, ct);

    public Task<ChallengeAdministrationDTO> CreateAsync(ChallengeDraftDTO draft, CancellationToken ct) =>
        http.Request<ChallengeAdministrationDTO>(HttpMethod.Post, Root, draft, ct);

    public Task<ChallengeAdministrationDTO> UpdateAsync(Guid id, UpdateChallengeRequest request, CancellationToken ct) =>
        http.Request<ChallengeAdministrationDTO>(HttpMethod.Put, $"{Root}/{id}", request, ct);

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        using var response = await http.Send(HttpMethod.Delete, $"{Root}/{id}", null, ct);
    }

    public Task<ChallengeAdministrationDTO> CopyAsync(Guid id, bool teams, CancellationToken ct) =>
        http.Request<ChallengeAdministrationDTO>(HttpMethod.Post, $"{Root}/{id}/copy{(teams ? "?teams=true" : "")}", null, ct);

    public Task<ChallengeAdministrationDTO> ActAsync(Guid id, ChallengeAdminAction action, ChallengeActionRequest request, CancellationToken ct) =>
        http.Request<ChallengeAdministrationDTO>(HttpMethod.Post, $"{Root}/{id}/{action.ToString().ToLowerInvariant()}", request, ct);

    public Task<ChallengeStandingsDTO> GetStandingsAsync(Guid id, CancellationToken ct) =>
        http.Request<ChallengeStandingsDTO>(HttpMethod.Get, $"{Root}/{id}/standings", null, ct);

    public async Task<IReadOnlyList<ChallengeTrophyDTO>> ListTrophiesAsync(Guid id, CancellationToken ct) =>
        await http.Request<List<ChallengeTrophyDTO>>(HttpMethod.Get, $"{Root}/{id}/trophies", null, ct);

    public async Task WithdrawTrophyAsync(Guid id, Guid trophyId, WithdrawTrophyRequest request, CancellationToken ct)
    {
        using var response = await http.Send(HttpMethod.Post, $"{Root}/{id}/trophies/{trophyId}/withdraw", request, ct);
    }

    public async Task<IReadOnlyList<ChallengeHistoryEntryDTO>> GetHistoryAsync(Guid id, CancellationToken ct) =>
        await http.Request<List<ChallengeHistoryEntryDTO>>(HttpMethod.Get, $"{Root}/{id}/history", null, ct);

    public Task<ChallengeTeamsAdministrationDTO> GetTeamsAsync(Guid id, CancellationToken ct) => Teams(HttpMethod.Get, id, "", null, ct);

    public Task<ChallengeTeamsAdministrationDTO> CreateTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct) =>
        Teams(HttpMethod.Post, id, "", request, ct);

    public Task<ChallengeTeamsAdministrationDTO> RenameTeamAsync(Guid id, Guid teamId, ChallengeTeamNameRequest request, CancellationToken ct) =>
        Teams(HttpMethod.Put, id, $"/{teamId}", request, ct);

    public Task<ChallengeTeamsAdministrationDTO> RemoveTeamAsync(Guid id, Guid teamId, CancellationToken ct) => Teams(HttpMethod.Delete, id, $"/{teamId}", null, ct);

    public Task<ChallengeTeamsAdministrationDTO> MoveRiderAsync(Guid id, Guid participantId, MoveChallengeRiderRequest request, CancellationToken ct) =>
        Teams(HttpMethod.Put, id, $"/riders/{participantId}", request, ct);

    private Task<ChallengeTeamsAdministrationDTO> Teams(HttpMethod method, Guid id, string path, object? body, CancellationToken ct) =>
        http.Request<ChallengeTeamsAdministrationDTO>(method, $"{Root}/{id}/teams{path}", body, ct);
}

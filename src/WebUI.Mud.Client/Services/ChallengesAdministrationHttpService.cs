using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using VeloTime.Module.Challenges.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>WebAssembly access to the BFF challenge admin routes on the shared HttpClient.</summary>
public sealed class ChallengesAdministrationHttpService(HttpClient http) : IChallengesAdministrationService
{
    internal const string Root = "api/admin/challenges";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ChallengeSummaryDTO>> ListAsync(CancellationToken ct) =>
        await Request<List<ChallengeSummaryDTO>>(HttpMethod.Get, Root, null, ct);

    public Task<ChallengeAdministrationDTO> GetAsync(Guid id, CancellationToken ct) =>
        Request<ChallengeAdministrationDTO>(HttpMethod.Get, $"{Root}/{id}", null, ct);

    public Task<ChallengeAdministrationDTO> CreateAsync(ChallengeDraftDTO draft, CancellationToken ct) =>
        Request<ChallengeAdministrationDTO>(HttpMethod.Post, Root, draft, ct);

    public Task<ChallengeAdministrationDTO> UpdateAsync(Guid id, UpdateChallengeRequest request, CancellationToken ct) =>
        Request<ChallengeAdministrationDTO>(HttpMethod.Put, $"{Root}/{id}", request, ct);

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        using var response = await Send(HttpMethod.Delete, $"{Root}/{id}", null, ct);
    }

    public Task<ChallengeAdministrationDTO> CopyAsync(Guid id, CancellationToken ct) =>
        Request<ChallengeAdministrationDTO>(HttpMethod.Post, $"{Root}/{id}/copy", null, ct);

    public Task<ChallengeAdministrationDTO> ActAsync(Guid id, ChallengeAdminAction action, ChallengeActionRequest request, CancellationToken ct) =>
        Request<ChallengeAdministrationDTO>(HttpMethod.Post, $"{Root}/{id}/{action.ToString().ToLowerInvariant()}", request, ct);

    public Task<ChallengeStandingsDTO> GetStandingsAsync(Guid id, CancellationToken ct) =>
        Request<ChallengeStandingsDTO>(HttpMethod.Get, $"{Root}/{id}/standings", null, ct);

    public async Task<IReadOnlyList<ChallengeTrophyDTO>> ListTrophiesAsync(Guid id, CancellationToken ct) =>
        await Request<List<ChallengeTrophyDTO>>(HttpMethod.Get, $"{Root}/{id}/trophies", null, ct);

    public async Task WithdrawTrophyAsync(Guid id, Guid trophyId, WithdrawTrophyRequest request, CancellationToken ct)
    {
        using var response = await Send(HttpMethod.Post, $"{Root}/{id}/trophies/{trophyId}/withdraw", request, ct);
    }

    public async Task<IReadOnlyList<ChallengeHistoryEntryDTO>> GetHistoryAsync(Guid id, CancellationToken ct) =>
        await Request<List<ChallengeHistoryEntryDTO>>(HttpMethod.Get, $"{Root}/{id}/history", null, ct);

    private async Task<T> Request<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await Send(method, path, body, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct)
            ?? throw new ChallengeUiException(503, ChallengeUiCodes.RequestFailed);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return response;
        using (response) throw await Failure(response, ct);
    }

    /// <summary>Reads the BFF problem body: <c>code</c> and <c>errors</c>.</summary>
    private static async Task<ChallengeUiException> Failure(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        var code = ChallengeUiCodes.ForStatus(status);
        Dictionary<string, string[]>? errors = null;
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = problem.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text) code = text;
                if (root.TryGetProperty("errors", out var fields) && fields.ValueKind == JsonValueKind.Object)
                    errors = fields.Deserialize<Dictionary<string, string[]>>(Json);
            }
        }
        catch (JsonException) { }
        return new(status, code, errors);
    }
}

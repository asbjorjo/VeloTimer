using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using VeloTime.Module.Access.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>WebAssembly access to the BFF's riding team routes on the shared HttpClient.</summary>
public sealed class RidingTeamsHttpService(HttpClient http) : IRidingTeamsService
{
    private const string Root = "api/access/teams";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<RidingTeamDTO>> ListAsync(CancellationToken ct) => await Request<List<RidingTeamDTO>>(HttpMethod.Get, Root, null, ct);
    public Task<RidingTeamDTO> GetAsync(Guid id, CancellationToken ct) => Request<RidingTeamDTO>(HttpMethod.Get, $"{Root}/{id}", null, ct);
    public Task<RidingTeamDTO> CreateAsync(CreateRidingTeamRequest request, CancellationToken ct) => Request<RidingTeamDTO>(HttpMethod.Post, Root, request, ct);
    public Task<RidingTeamDTO> RenameAsync(Guid id, string name, CancellationToken ct) =>
        Request<RidingTeamDTO>(HttpMethod.Put, $"{Root}/{id}", new RenameRidingTeamRequest(name), ct);
    public Task DeleteAsync(Guid id, CancellationToken ct) => Send(HttpMethod.Delete, $"{Root}/{id}", null, ct);
    public Task<RidingTeamDTO> ReplaceLinkAsync(Guid id, string role, CancellationToken ct) =>
        Request<RidingTeamDTO>(HttpMethod.Post, $"{Root}/{id}/links/{Uri.EscapeDataString(role)}", null, ct);
    public Task<RidingTeamDTO> SetManagerAsync(Guid id, Guid userId, bool manages, CancellationToken ct) =>
        Request<RidingTeamDTO>(HttpMethod.Put, $"{Root}/{id}/people/{userId}", new SetRidingTeamManagerRequest(manages), ct);
    public Task<RidingTeamDTO> SharePowerAsync(Guid id, bool shares, CancellationToken ct) =>
        Request<RidingTeamDTO>(HttpMethod.Put, $"{Root}/{id}/power", new ShareRidingTeamPowerRequest(shares), ct);
    public Task RemoveAsync(Guid id, Guid userId, CancellationToken ct) => Send(HttpMethod.Delete, $"{Root}/{id}/people/{userId}", null, ct);
    public Task<RidingTeamInviteDTO> PreviewAsync(string token, CancellationToken ct) =>
        Request<RidingTeamInviteDTO>(HttpMethod.Post, $"{Root}/invite/preview", new AccessInviteTokenRequest(token), ct);
    public Task<RidingTeamDTO> AcceptAsync(string token, CancellationToken ct) =>
        Request<RidingTeamDTO>(HttpMethod.Post, $"{Root}/invite/accept", new AccessInviteTokenRequest(token), ct);

    private async Task<T> Request<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRaw(method, path, body, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new AccessUiException(503, AccessUiCodes.RequestFailed);
    }

    private async Task Send(HttpMethod method, string path, object? body, CancellationToken ct) => (await SendRaw(method, path, body, ct)).Dispose();

    private async Task<HttpResponseMessage> SendRaw(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        var response = await http.SendAsync(request, ct);
        try { await AccessAdministrationHttpService.EnsureSuccess(response, ct); }
        catch { response.Dispose(); throw; }
        return response;
    }
}

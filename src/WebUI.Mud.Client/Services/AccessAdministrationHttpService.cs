using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>WebAssembly access to the BFF Access routes on the shared HttpClient.</summary>
public sealed class AccessAdministrationHttpService(HttpClient http) : IAccessAdministrationService
{
    internal const string AdminRoot = "api/admin/access";
    internal const string UserRoot = "api/access";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<AccessGrantView>> ListGrantsAsync(string objectType, Guid? objectId, bool includeRevoked, CancellationToken ct) =>
        await Request<List<AccessGrantView>>(HttpMethod.Get, $"{AdminRoot}/grants{Query(objectType, objectId)}&includeRevoked={(includeRevoked ? "true" : "false")}", null, ct);

    public async Task<IReadOnlyList<AccessInviteDTO>> ListInvitesAsync(string objectType, Guid? objectId, CancellationToken ct) =>
        await Request<List<AccessInviteDTO>>(HttpMethod.Get, $"{AdminRoot}/invites{Query(objectType, objectId)}", null, ct);

    public Task<AccessInviteCreatedDTO> CreateInviteAsync(CreateAccessInviteRequest request, CancellationToken ct) =>
        Request<AccessInviteCreatedDTO>(HttpMethod.Post, $"{AdminRoot}/invites", request, ct);

    public Task RevokeInviteAsync(Guid id, CancellationToken ct) => Send(HttpMethod.Delete, $"{AdminRoot}/invites/{id}", null, ct);

    public Task<AccessGrantView> GrantAsync(GrantAccessRequest request, CancellationToken ct) =>
        Request<AccessGrantView>(HttpMethod.Post, $"{AdminRoot}/grants", request, ct);

    public Task<AccessGrantDTO> CoachRiderAsync(CoachRiderRequest request, CancellationToken ct) =>
        Request<AccessGrantDTO>(HttpMethod.Post, $"{AdminRoot}/coached-riders", request, ct);

    public Task<TransponderOwnerPage> SearchUsersAsync(string query, int offset, CancellationToken ct) =>
        Request<TransponderOwnerPage>(HttpMethod.Get, $"{AdminRoot}/users?query={Uri.EscapeDataString(query)}&offset={offset}", null, ct);

    public async Task<IReadOnlyList<AccessAuditView>> ListAuditAsync(string objectType, Guid? objectId, CancellationToken ct) =>
        await Request<List<AccessAuditView>>(HttpMethod.Get, $"{AdminRoot}/audit{Query(objectType, objectId)}", null, ct);

    public Task RevokeGrantAsync(Guid id, CancellationToken ct) => Send(HttpMethod.Delete, $"{UserRoot}/grants/{id}", null, ct);

    public async Task<IReadOnlyList<AccessGrantDTO>> MyGrantsAsync(CancellationToken ct) =>
        await Request<List<AccessGrantDTO>>(HttpMethod.Get, $"{UserRoot}/me/grants", null, ct);

    public Task<AccessInvitePreviewDTO> PreviewInviteAsync(string token, CancellationToken ct) =>
        Request<AccessInvitePreviewDTO>(HttpMethod.Post, $"{UserRoot}/invites/preview", new AccessInviteTokenRequest(token), ct);

    public Task<AccessGrantDTO> AcceptInviteAsync(string token, CancellationToken ct) =>
        Request<AccessGrantDTO>(HttpMethod.Post, $"{UserRoot}/invites/accept", new AccessInviteTokenRequest(token), ct);

    public async Task<IReadOnlyList<AccessGrantDTO>> MyCoachesAsync(CancellationToken ct) =>
        await Request<List<AccessGrantDTO>>(HttpMethod.Get, $"{UserRoot}/me/coaches", null, ct);

    public async Task<IReadOnlyList<AccessInviteDTO>> MyCoachInvitesAsync(CancellationToken ct) =>
        await Request<List<AccessInviteDTO>>(HttpMethod.Get, $"{UserRoot}/me/coach-invites", null, ct);

    public Task<AccessInviteCreatedDTO> CreateCoachInviteAsync(CreateCoachInviteRequest request, CancellationToken ct) =>
        Request<AccessInviteCreatedDTO>(HttpMethod.Post, $"{UserRoot}/me/coach-invites", request, ct);

    public Task<AccessGrantDTO> AddCoachByEmailAsync(AddCoachByEmailRequest request, CancellationToken ct) =>
        Request<AccessGrantDTO>(HttpMethod.Post, $"{UserRoot}/me/coaches", request, ct);

    public Task RevokeCoachAsync(Guid grantId, CancellationToken ct) => Send(HttpMethod.Delete, $"{UserRoot}/me/coaches/{grantId}", null, ct);

    public Task RevokeCoachInviteAsync(Guid inviteId, CancellationToken ct) => Send(HttpMethod.Delete, $"{UserRoot}/me/coach-invites/{inviteId}", null, ct);

    public async Task<IReadOnlyList<AccessAuditView>> MyCoachHistoryAsync(CancellationToken ct) =>
        await Request<List<AccessAuditView>>(HttpMethod.Get, $"{UserRoot}/me/coach-history", null, ct);

    public async Task<IReadOnlyList<PersonalTokenDTO>> MyTokensAsync(CancellationToken ct) =>
        await Request<List<PersonalTokenDTO>>(HttpMethod.Get, $"{UserRoot}/me/tokens", null, ct);

    public Task<PersonalTokenCreatedDTO> CreateTokenAsync(CreatePersonalTokenRequest request, CancellationToken ct) =>
        Request<PersonalTokenCreatedDTO>(HttpMethod.Post, $"{UserRoot}/me/tokens", request, ct);

    public Task RevokeTokenAsync(Guid tokenId, CancellationToken ct) => Send(HttpMethod.Delete, $"{UserRoot}/me/tokens/{tokenId}", null, ct);

    private static string Query(string objectType, Guid? objectId) =>
        $"?objectType={Uri.EscapeDataString(objectType)}{(objectId is { } id ? $"&objectId={id}" : "")}";

    private async Task Send(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRaw(method, path, body, ct);
        await EnsureSuccess(response, ct);
    }

    private async Task<T> Request<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRaw(method, path, body, ct);
        await EnsureSuccess(response, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new AccessUiException(503, AccessUiCodes.RequestFailed);
    }

    private async Task<HttpResponseMessage> SendRaw(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        return await http.SendAsync(request, ct);
    }

    /// <summary>Reads the BFF problem body's <c>code</c>.</summary>
    public static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var status = (int)response.StatusCode;
        var code = status == 401 ? AccessUiCodes.AuthenticationRequired : AccessUiCodes.RequestFailed;
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (problem.RootElement.ValueKind == JsonValueKind.Object && problem.RootElement.TryGetProperty("code", out var value) &&
                value.ValueKind == JsonValueKind.String && value.GetString() is { } text) code = text;
        }
        catch (JsonException) { }
        throw new AccessUiException(status, code);
    }
}

using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>WebAssembly access to the BFF info-screen admin routes on the shared HttpClient.</summary>
public sealed class DisplaysAdministrationHttpService(HttpClient http) : IDisplaysAdministrationService
{
    internal const string Root = "api/admin/displays";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<DisplaySummaryDTO>> ListAsync(Guid? facilityId, CancellationToken ct) =>
        await Request<List<DisplaySummaryDTO>>(HttpMethod.Get, facilityId is { } id ? $"{Root}?facilityId={id}" : Root, null, ct);

    public Task<DisplayAdministrationDTO> GetAsync(Guid id, CancellationToken ct) =>
        Request<DisplayAdministrationDTO>(HttpMethod.Get, $"{Root}/{id}", null, ct);

    public Task<DisplayAdministrationDTO> CreateAsync(DisplayDraftDTO draft, CancellationToken ct) =>
        Request<DisplayAdministrationDTO>(HttpMethod.Post, Root, draft, ct);

    public Task<DisplayAdministrationDTO> UpdateAsync(Guid id, UpdateDisplayRequest request, CancellationToken ct) =>
        Request<DisplayAdministrationDTO>(HttpMethod.Put, $"{Root}/{id}", request, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct) => Send(HttpMethod.Delete, $"{Root}/{id}", null, ct);

    public Task<DisplayAdministrationDTO> DuplicateAsync(Guid id, DuplicateDisplayRequest request, CancellationToken ct) =>
        Request<DisplayAdministrationDTO>(HttpMethod.Post, $"{Root}/{id}/duplicate", request, ct);

    public Task<DisplayContentDTO> PreviewAsync(DisplayDraftDTO draft, CancellationToken ct) =>
        Request<DisplayContentDTO>(HttpMethod.Post, $"{Root}/preview", draft, ct);

    public async Task<IReadOnlyList<DisplayAssetDTO>> ListAssetsAsync(CancellationToken ct) =>
        await Request<List<DisplayAssetDTO>>(HttpMethod.Get, $"{Root}/assets", null, ct);

    public Task<DisplayAssetUploadDTO> UploadAssetAsync(UploadDisplayAssetRequest request, CancellationToken ct) =>
        Request<DisplayAssetUploadDTO>(HttpMethod.Post, $"{Root}/assets", request, ct);

    public Task<DisplayAssetDTO> RenameAssetAsync(Guid id, RenameDisplayAssetRequest request, CancellationToken ct) =>
        Request<DisplayAssetDTO>(HttpMethod.Put, $"{Root}/assets/{id}", request, ct);

    public Task DeleteAssetAsync(Guid id, CancellationToken ct) => Send(HttpMethod.Delete, $"{Root}/assets/{id}", null, ct);

    public Task<FacilityScreenAccessDTO> GetFacilityAccessAsync(Guid facilityId, CancellationToken ct) =>
        Request<FacilityScreenAccessDTO>(HttpMethod.Get, $"{Root}/facility-access/{facilityId}", null, ct);

    public Task<FacilityScreenAccessDTO> UpdateFacilityAccessAsync(Guid facilityId, UpdateFacilityScreenAccessRequest request, CancellationToken ct) =>
        Request<FacilityScreenAccessDTO>(HttpMethod.Put, $"{Root}/facility-access/{facilityId}", request, ct);

    private async Task Send(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRaw(method, path, body, ct);
        await EnsureSuccess(response, ct);
    }

    private async Task<T> Request<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRaw(method, path, body, ct);
        await EnsureSuccess(response, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct)
            ?? throw new DisplayUiException(503, DisplayUiCodes.RequestFailed);
    }

    private async Task<HttpResponseMessage> SendRaw(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        return await http.SendAsync(request, ct);
    }

    /// <summary>Reads the BFF problem body: <c>code</c>, <c>errors</c> and, for an asset in use, <c>displays</c>.</summary>
    public static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var status = (int)response.StatusCode;
        var code = status switch
        {
            401 => DisplayUiCodes.AuthenticationRequired,
            403 => DisplayUiCodes.Forbidden,
            _ => DisplayUiCodes.RequestFailed
        };
        Dictionary<string, string[]>? errors = null;
        List<DisplayReferenceDTO>? references = null;
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = problem.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text) code = text;
                if (root.TryGetProperty("errors", out var fields) && fields.ValueKind == JsonValueKind.Object)
                    errors = fields.Deserialize<Dictionary<string, string[]>>(Json);
                if (root.TryGetProperty("displays", out var displays) && displays.ValueKind == JsonValueKind.Array)
                    references = displays.Deserialize<List<DisplayReferenceDTO>>(Json);
            }
        }
        catch (JsonException) { }
        throw new DisplayUiException(status, code, errors, references);
    }
}

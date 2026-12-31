using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>WebAssembly access to the BFF notification routes on the shared HttpClient.</summary>
public sealed class NotificationsHttpService(HttpClient http) : INotificationsService, IBugReportService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<NotificationsRead> ActiveAsync(string? etag, CancellationToken ct, Guid? facilityId = null)
    {
        var path = facilityId is { } id ? $"api/notifications/active?{NotificationRoutes.FacilityQuery}={id:D}" : "api/notifications/active";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        // The ETag is ours to send; keep the browser cache out of the way.
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        if (etag is not null && EntityTagHeaderValue.TryParse(etag, out var tag)) request.Headers.IfNoneMatch.Add(tag);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotModified) return new(null, etag);
        await EnsureSuccess(response, ct);
        var list = await response.Content.ReadFromJsonAsync<ActiveNotificationsDTO>(Json, ct)
            ?? throw new NotificationUiException(503, NotificationErrorCodes.RequestFailed);
        return new(list, response.Headers.ETag?.ToString());
    }

    public Task HideAsync(Guid id, NotificationHideOption option, CancellationToken ct) =>
        Send(HttpMethod.Put, $"api/notifications/{id}/hide", new HideNotificationRequest(option), ct);

    public Task UnhideAsync(Guid id, CancellationToken ct) =>
        Send(HttpMethod.Delete, $"api/notifications/{id}/hide", null, ct);

    public async Task<IReadOnlyList<NotificationAdministrationDTO>> AdministrationAsync(CancellationToken ct) =>
        await Request<List<NotificationAdministrationDTO>>(HttpMethod.Get, "api/admin/notifications", null, ct);

    public Task<NotificationAdministrationDTO> GetAsync(Guid id, CancellationToken ct) =>
        Request<NotificationAdministrationDTO>(HttpMethod.Get, $"api/admin/notifications/{id}", null, ct);

    public Task<NotificationAdministrationDTO> CreateAsync(CreateNotificationRequest request, CancellationToken ct) =>
        Request<NotificationAdministrationDTO>(HttpMethod.Post, "api/admin/notifications", request, ct);

    public Task<NotificationAdministrationDTO> UpdateAsync(Guid id, UpdateNotificationRequest request, CancellationToken ct) =>
        Request<NotificationAdministrationDTO>(HttpMethod.Put, $"api/admin/notifications/{id}", request, ct);

    public Task<NotificationAdministrationDTO> EndAsync(Guid id, long version, CancellationToken ct) =>
        Request<NotificationAdministrationDTO>(HttpMethod.Post, $"api/admin/notifications/{id}/end", new EndNotificationRequest(version), ct);

    Task IBugReportService.SendAsync(CreateBugReportRequest request, CancellationToken ct) =>
        Send(HttpMethod.Post, "api/bug-reports", request, ct);

    async Task<IReadOnlyList<BugReportDTO>> IBugReportService.ListAsync(bool handled, CancellationToken ct) =>
        await Request<List<BugReportDTO>>(HttpMethod.Get, $"api/admin/bug-reports?handled={(handled ? "true" : "false")}", null, ct);

    Task IBugReportService.SetHandledAsync(Guid id, bool handled, CancellationToken ct) =>
        Send(HttpMethod.Put, $"api/admin/bug-reports/{id}/handled", new SetBugReportHandledRequest(handled), ct);

    Task IBugReportService.DeleteAsync(Guid id, CancellationToken ct) =>
        Send(HttpMethod.Delete, $"api/admin/bug-reports/{id}", null, ct);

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
            ?? throw new NotificationUiException(503, NotificationErrorCodes.RequestFailed);
    }

    private async Task<HttpResponseMessage> SendRaw(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        return await http.SendAsync(request, ct);
    }

    private static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var status = (int)response.StatusCode;
        var code = NotificationErrorCodes.RequestFailed;
        Dictionary<string, string[]>? errors = null;
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (problem.RootElement.TryGetProperty("code", out var value) && value.GetString() is { } text) code = text;
            if (problem.RootElement.TryGetProperty("errors", out var fields) && fields.ValueKind == JsonValueKind.Object)
                errors = fields.Deserialize<Dictionary<string, string[]>>(Json);
        }
        catch (JsonException) { }
        throw new NotificationUiException(status, code, errors);
    }
}

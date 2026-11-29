using System.Text.Json;
using Microsoft.JSInterop;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

// Same browser-origin BFF in BOTH interactive modes. No tokens or ticket properties
// leave the server; no HttpContext captured by a long-lived server circuit.
public sealed class NotificationsBrowserService(IJSRuntime js) : INotificationsService, IAsyncDisposable
{
    // The hosted WASM client's wwwroot is published at the app root, not _content.
    // Keep this relative to the document base for deployments below a path base.
    public const string ModulePath = "./notifications.js";

    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private Task<IJSObjectReference>? _module;
    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>(
        "import", ModulePath).AsTask();

    private sealed record BrowserResponse(int Status, string Body, bool Authenticated, bool HasSession);
    private sealed record Response<T>(T Body, bool Authenticated, bool HasSession);
    private async Task<Response<T>> RequestWithMetadata<T>(string path, string method, object? body, CancellationToken ct)
    {
        var module = await Module;
        var id = Guid.NewGuid().ToString("N");
        using var cancel = ct.Register(() => { _ = Abort(module, id); });
        var response = await module.InvokeAsync<BrowserResponse>("request", ct, id, path, method,
            body is null ? null : JsonSerializer.Serialize(body, _json));
        ct.ThrowIfCancellationRequested();
        if (response.Status is < 200 or >= 300) throw new NotificationUiException(response.Status, ProblemCode(response.Body));
        var result = JsonSerializer.Deserialize<T>(response.Body, _json) ?? throw new NotificationUiException(503, "notifications.request_failed");
        return new(result, response.Authenticated, response.Authenticated && response.HasSession);
    }
    private async Task Send(string path, string method, object? body, CancellationToken ct)
    {
        var module = await Module;
        var id = Guid.NewGuid().ToString("N");
        using var cancel = ct.Register(() => { _ = Abort(module, id); });
        var response = await module.InvokeAsync<BrowserResponse>("request", ct, id, path, method,
            body is null ? null : JsonSerializer.Serialize(body, _json));
        ct.ThrowIfCancellationRequested();
        if (response.Status is < 200 or >= 300) throw new NotificationUiException(response.Status, ProblemCode(response.Body));
    }
    private static string ProblemCode(string body)
    {
        try
        {
            using var problem = JsonDocument.Parse(body);
            if (problem.RootElement.TryGetProperty("code", out var value) && value.GetString() is { } code) return code;
        }
        catch (JsonException) { }
        return "notifications.request_failed";
    }
    private async Task<T> Request<T>(string path, string method, object? body, CancellationToken ct) =>
        (await RequestWithMetadata<T>(path, method, body, ct)).Body;
    private static async Task Abort(IJSObjectReference module, string id)
    {
        try { await module.InvokeVoidAsync("abort", id); }
        catch (Exception e) when (e is JSException or JSDisconnectedException or ObjectDisposedException) { }
    }

    public async Task<NotificationUiSnapshot> ActiveAsync(CancellationToken ct)
    {
        var result = await RequestWithMetadata<ActiveNotificationsDTO>("/api/notifications/active", "GET", null, ct);
        return new(result.Body, result.Authenticated, result.HasSession);
    }
    public Task<IReadOnlyList<NotificationAdministrationDTO>> AdministrationAsync(CancellationToken ct) =>
        Request<IReadOnlyList<NotificationAdministrationDTO>>("/api/admin/notifications", "GET", null, ct);
    public Task HideAsync(Guid id, NotificationHideOption option, CancellationToken ct) =>
        Send($"/api/notifications/{id}/hide", "PUT", new HideNotificationRequest(option), ct);
    public Task UnhideAsync(Guid id, CancellationToken ct) =>
        Send($"/api/notifications/{id}/hide", "DELETE", null, ct);
    public Task<NotificationAdministrationDTO> GetAsync(Guid id, CancellationToken ct) =>
        Request<NotificationAdministrationDTO>($"/api/admin/notifications/{id}", "GET", null, ct);
    public Task<NotificationAdministrationDTO> CreateAsync(CreateNotificationRequest request, CancellationToken ct) =>
        Request<NotificationAdministrationDTO>("/api/admin/notifications", "POST", request, ct);
    public Task<NotificationAdministrationDTO> UpdateAsync(Guid id, UpdateNotificationRequest request, CancellationToken ct) =>
        Request<NotificationAdministrationDTO>($"/api/admin/notifications/{id}", "PUT", request, ct);
    public Task<NotificationAdministrationDTO> EndAsync(Guid id, long version, CancellationToken ct) =>
        Request<NotificationAdministrationDTO>($"/api/admin/notifications/{id}/end", "POST", new EndNotificationRequest(version), ct);
    public async ValueTask DisposeAsync()
    {
        if (_module is null) return;
        try { await (await _module).DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }
}

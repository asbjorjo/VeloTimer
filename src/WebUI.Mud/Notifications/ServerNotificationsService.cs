using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Notifications;

/// <summary>
/// Server rendering (prerender and interactive circuits). Reads go straight to the Notifications API; during prerender
/// the browser's hide cookies are merged in so the first paint is already right. A circuit cannot set cookies, so
/// hides go through the browser to the BFF, which owns the cookies.
/// </summary>
public sealed class ServerNotificationsService(
    NotificationListReader reader,
    INotificationsClient client,
    AuthenticationStateProvider authentication,
    IHttpContextAccessor httpContextAccessor,
    IJSRuntime js,
    AntiforgeryStateProvider antiforgery) : INotificationsService
{
    public async Task<NotificationsRead> ActiveAsync(string? etag, CancellationToken ct, Guid? facilityId = null)
    {
        var state = await authentication.GetAuthenticationStateAsync();
        var list = await reader.ReadAsync(state.User.Identity?.IsAuthenticated == true, ct, facilityId);
        // In a circuit the HttpContext is the long-lived hub connection, whose cookies are stale.
        if (httpContextAccessor.HttpContext is not { } http || http.Request.Path.StartsWithSegments("/_blazor"))
            return new(list, null, IncludesBrowserHides: false);
        return new(HiddenNoticeCookies.Merge(list, HiddenNoticeCookies.Read(http.Request.Cookies)), null);
    }

    public Task HideAsync(Guid id, NotificationHideOption option, CancellationToken ct) =>
        Browser("PUT", $"api/notifications/{id}/hide", $$"""{"for":"{{Wire(option)}}"}""", ct);

    public Task UnhideAsync(Guid id, CancellationToken ct) =>
        Browser("DELETE", $"api/notifications/{id}/hide", null, ct);

    public async Task<IReadOnlyList<NotificationAdministrationDTO>> AdministrationAsync(CancellationToken ct) =>
        (await Call(() => client.ListNotificationsAsync(ct))).ToList();

    public Task<NotificationAdministrationDTO> GetAsync(Guid id, CancellationToken ct) =>
        Call(() => client.GetNotificationAsync(id, ct));

    public Task<NotificationAdministrationDTO> CreateAsync(CreateNotificationRequest request, CancellationToken ct) =>
        Call(() => client.CreateNotificationAsync(request, ct));

    public Task<NotificationAdministrationDTO> UpdateAsync(Guid id, UpdateNotificationRequest request, CancellationToken ct) =>
        Call(() => client.UpdateNotificationAsync(id, request, ct));

    public Task<NotificationAdministrationDTO> EndAsync(Guid id, long version, CancellationToken ct) =>
        Call(() => client.EndNotificationAsync(id, new EndNotificationRequest(version), ct));

    private async Task Browser(string method, string path, string? body, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>();
        if (antiforgery.GetAntiforgeryToken() is { Value: { } token }) headers["X-CSRF-TOKEN"] = token;
        if (body is not null) headers["Content-Type"] = "application/json";
        await js.InvokeVoidAsync("fetch", ct, path, new { method, headers, body, credentials = "same-origin", cache = "no-store" });
    }

    private static string Wire(NotificationHideOption option) => option switch
    {
        NotificationHideOption.Good => "good",
        NotificationHideOption.Day => "day",
        _ => "session"
    };

    internal static async Task<T> Call<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (ApiException<VeloTime.Module.Notifications.Client.HttpValidationProblemDetails> exception)
        {
            throw new NotificationUiException(exception.StatusCode, NotificationErrorCodes.Invalid,
                exception.Result.Errors?.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        }
        catch (ApiException<ProblemDetails> exception)
        {
            throw new NotificationUiException(exception.StatusCode, exception.Result.Code ?? NotificationErrorCodes.RequestFailed);
        }
        catch (ApiException exception)
        {
            throw new NotificationUiException(exception.StatusCode, exception.StatusCode switch
            {
                401 => NotificationErrorCodes.AuthenticationRequired,
                403 => NotificationErrorCodes.Forbidden,
                _ => NotificationErrorCodes.RequestFailed
            });
        }
        catch (HttpRequestException)
        {
            throw new NotificationUiException(503, NotificationErrorCodes.DependencyUnavailable);
        }
    }
}

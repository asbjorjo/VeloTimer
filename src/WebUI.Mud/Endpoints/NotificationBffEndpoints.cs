using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Notifications;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class NotificationBffEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static void MapNotificationBffEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Readers may be anonymous. An expired or rejected sign-in silently reads the anonymous list.
        var reader = endpoints.MapGroup("/api/notifications");
        reader.AddEndpointFilter(Guard);
        reader.MapGet("/active", Active);
        reader.MapPut("/{id:guid}/hide", Hide);
        reader.MapDelete("/{id:guid}/hide", Unhide);

        var admin = endpoints.MapGroup("/api/admin/notifications").RequireAuthorization(new AuthorizeAttribute
        {
            AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme,
            Policy = VeloTime.Module.Access.Interface.AccessPolicies.Notifications
        });
        admin.AddEndpointFilter(Guard);
        admin.MapGet("", (INotificationsClient client, CancellationToken ct) =>
            client.ListNotificationsAsync(ct));
        admin.MapGet("/{id:guid}", (Guid id, INotificationsClient client, CancellationToken ct) =>
            client.GetNotificationAsync(id, ct));
        admin.MapPost("", async (CreateNotificationRequest body, INotificationsClient client, CancellationToken ct) =>
        {
            var result = await client.CreateNotificationAsync(body, ct);
            return Results.Created($"/api/admin/notifications/{result.Id}", result);
        });
        admin.MapPut("/{id:guid}", (Guid id, UpdateNotificationRequest body, INotificationsClient client, CancellationToken ct) =>
            client.UpdateNotificationAsync(id, body, ct));
        admin.MapPost("/{id:guid}/end", (Guid id, EndNotificationRequest body, INotificationsClient client, CancellationToken ct) =>
            client.EndNotificationAsync(id, body, ct));
    }

    /// <summary>The form behind the beta banner's "Report a bug", and the reports for platform admins.</summary>
    internal static void MapBugReportBffEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/bug-reports")
            .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme })
            .AddEndpointFilter(Guard)
            .MapPost("", async (CreateBugReportRequest body, INotificationsClient client, CancellationToken ct) =>
            {
                await client.CreateBugReportAsync(body, ct);
                return Results.NoContent();
            });

        var admin = endpoints.MapGroup("/api/admin/bug-reports").RequireAuthorization(new AuthorizeAttribute
        {
            AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme,
            Policy = VeloTime.Module.Access.Interface.AccessPolicies.BugReports
        });
        admin.AddEndpointFilter(Guard);
        admin.MapGet("", (INotificationsClient client, CancellationToken ct, bool handled = false) => client.ListBugReportsAsync(handled, ct));
        admin.MapPut("/{id:guid}/handled", async (Guid id, SetBugReportHandledRequest body, INotificationsClient client, CancellationToken ct) =>
        {
            await client.SetBugReportHandledAsync(id, body, ct);
            return Results.NoContent();
        });
        admin.MapDelete("/{id:guid}", async (Guid id, INotificationsClient client, CancellationToken ct) =>
        {
            await client.DeleteBugReportAsync(id, ct);
            return Results.NoContent();
        });
    }

    /// <summary>Global notices plus the page facility's (query <c>facilityId</c>) and the rider's home facility's.</summary>
    private static async Task<IResult> Active(HttpContext http, NotificationListReader reader, CancellationToken ct)
    {
        Guid? facility = Guid.TryParse(http.Request.Query[NotificationRoutes.FacilityQuery].FirstOrDefault(), out var id) && id != Guid.Empty
            ? id : null;
        var list = await reader.ReadAsync(await SignedIn(http), ct, facility);
        var entries = HiddenNoticeCookies.Read(http.Request.Cookies);
        var kept = HiddenNoticeCookies.Prune(entries, list);
        if (!HiddenNoticeCookies.SameEntries(entries, kept)) HiddenNoticeCookies.Write(http, kept);
        var merged = HiddenNoticeCookies.Merge(list, kept);

        var etag = ETag(merged);
        http.Response.Headers.ETag = etag;
        if (http.Request.Headers.IfNoneMatch.Any(value => value is not null &&
                value.Split(',').Any(tag => tag.Trim() == etag || tag.Trim() == "*")))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Json(merged, Json);
    }

    private static async Task<IResult> Hide(Guid id, HideNotificationRequest body, HttpContext http,
        INotificationsClient client, TimeProvider time, CancellationToken ct)
    {
        if (!Enum.IsDefined(body.For)) return Problem(400, NotificationErrorCodes.Invalid);
        var entries = HiddenNoticeCookies.Read(http.Request.Cookies);
        if (NotificationHideOptions.IsStoredByApi(body.For) && await SignedIn(http))
        {
            try
            {
                await client.HideNotificationAsync(id, body, ct);
                if (entries.Remove(id)) HiddenNoticeCookies.Write(http, entries);
                return Results.NoContent();
            }
            // An expired sign-in keeps the choice in this browser instead.
            catch (ApiException exception) when (exception.StatusCode == 401) { }
        }
        entries[id] = new(id, body.For, time.GetUtcNow());
        HiddenNoticeCookies.Write(http, entries);
        return Results.NoContent();
    }

    private static async Task<IResult> Unhide(Guid id, HttpContext http, INotificationsClient client, CancellationToken ct)
    {
        var entries = HiddenNoticeCookies.Read(http.Request.Cookies);
        if (entries.Remove(id)) HiddenNoticeCookies.Write(http, entries);
        if (await SignedIn(http))
        {
            try { await client.UnhideNotificationAsync(id, ct); }
            catch (ApiException exception) when (exception.StatusCode == 401) { }
        }
        return Results.NoContent();
    }

    private static async Task<bool> SignedIn(HttpContext http) =>
        (await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme)).Succeeded;

    /// <summary>Changes when anything the reader sees changes; the server clock is left out.</summary>
    internal static string ETag(ActiveNotificationsDTO list)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { list.NextChangeAtUtc, list.Items }, Json);
        return "\"" + Convert.ToBase64String(SHA256.HashData(bytes), 0, 18).Replace('+', '-').Replace('/', '_') + "\"";
    }

    private static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            if (!HttpMethods.IsGet(http.Request.Method))
                await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            return await next(context);
        }
        catch (AntiforgeryValidationException) { return Problem(400, NotificationErrorCodes.RequestFailed); }
        catch (ApiException<VeloTime.Module.Notifications.Client.HttpValidationProblemDetails> e)
        {
            return Results.ValidationProblem(e.Result.Errors.ToDictionary(p => p.Key, p => p.Value.ToArray()),
                statusCode: e.StatusCode, extensions: new Dictionary<string, object?> { ["code"] = NotificationErrorCodes.Invalid });
        }
        catch (ApiException<ProblemDetails> e) { return Problem(e.StatusCode, e.Result.Code ?? NotificationErrorCodes.RequestFailed); }
        catch (ApiException e)
        {
            return Problem(e.StatusCode is >= 400 and <= 599 ? e.StatusCode : 503,
                e.StatusCode switch
                {
                    401 => NotificationErrorCodes.AuthenticationRequired,
                    403 => NotificationErrorCodes.Forbidden,
                    _ => NotificationErrorCodes.RequestFailed
                });
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException)
        { return Problem(503, NotificationErrorCodes.DependencyUnavailable); }
        catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested)
        { return Problem(503, NotificationErrorCodes.DependencyUnavailable); }
    }

    private static IResult Problem(int status, string code) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });
}

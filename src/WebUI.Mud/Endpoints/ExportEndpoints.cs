using Microsoft.AspNetCore.WebUtilities;
using VeloTime.Module.Export.Interface;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Services;
using FromServices = Microsoft.AspNetCore.Mvc.FromServicesAttribute;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// BFF routes for sending sessions to services (docs/session-export-plan.md, api/export-contract.md). Everything acts on
/// the signed-in rider only; the shared BFF filter turns <see cref="ExportFailure"/> into a problem with its code.
/// </summary>
internal static class ExportEndpoints
{
    internal const string WebhookClient = "export-webhooks";
    /// <summary>Strava's callback; {key} is the webhook verify token, checked by the Export API.</summary>
    internal const string StravaWebhookRoute = "/webhooks/strava/{key}";
    /// <summary>Strava's events are a few hundred bytes.</summary>
    private const int MaximumWebhookBody = 16 * 1024;

    /// <summary>Routes under the antiforgery-checked <c>/api</c> group.</summary>
    internal static void MapExportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization();
        me.MapGet("/export/connections", async (HttpContext http, [FromServices] IExportService export, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await export.GetConnectionsAsync(cancellationToken));
        });
        me.MapPost("/export/connections/{provider}/authorize", async (string provider, StartExportConnectionRequest request,
            [FromServices] IExportService export, CancellationToken cancellationToken) =>
            Results.Ok(new ExportAuthorizeDTO(await export.StartConnectAsync(provider, request.ReturnPath ?? ExportRoutes.AccountPage, cancellationToken))));
        me.MapDelete("/export/connections/{provider}", async (string provider, [FromServices] IExportService export, CancellationToken cancellationToken) =>
        {
            await export.DisconnectAsync(provider, cancellationToken);
            return Results.NoContent();
        });
        me.MapPut("/export/connections/{provider}/auto-export", async (string provider, UpdateAutoExportRequest request,
            [FromServices] IExportService export, CancellationToken cancellationToken) =>
            Results.Ok(await export.SetAutoExportAsync(provider, request, cancellationToken)));
        me.MapGet("/export/lap-points", async (HttpContext http, [FromServices] IExportService export, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await export.GetLapPointsAsync(cancellationToken));
        });
        me.MapPut("/export/lap-points/{facilityId:guid}", async (Guid facilityId, UpdateExportLapPointsRequest request,
            [FromServices] IExportService export, CancellationToken cancellationToken) =>
            request.CoursePointIds is { } points && SessionLapPoints.IsValid(points)
                ? Results.Ok(await export.SaveLapPointsAsync(facilityId, points, cancellationToken))
                : Results.Problem(statusCode: 400, detail: SessionLapPoints.Invalid));
        me.MapPost("/sessions/{id:guid}/exports", async (Guid id, SendSessionRequest request, [FromServices] IExportService export,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Provider) || string.IsNullOrWhiteSpace(request.Name))
                return Results.Problem(statusCode: 400, detail: "Name the service and the activity.");
            if (!SessionLapPoints.IsValid(request.LapPoints)) return Results.Problem(statusCode: 400, detail: SessionLapPoints.Invalid);
            return Results.Accepted($"/{ExportRoutes.SessionExports(id)}", await export.SendSessionAsync(id, request, cancellationToken));
        });
        me.MapGet("/sessions/{id:guid}/exports", async (Guid id, HttpContext http, [FromServices] IExportService export, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await export.GetSessionExportsAsync(id, cancellationToken));
        });
    }

    /// <summary>
    /// Routes outside <c>/api</c>: the Strava consent redirect (a top-level browser GET, so no antiforgery token; the
    /// Export API checks the state it signed for this rider) and the anonymous Strava webhook, forwarded unchanged.
    /// </summary>
    internal static void MapExportRedirectEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ExportRoutes.StravaCallback, StravaCallback).RequireAuthorization().ExcludeFromDescription();
        endpoints.MapGet(StravaWebhookRoute, ForwardStravaVerification).AllowAnonymous().ExcludeFromDescription();
        endpoints.MapPost(StravaWebhookRoute, ForwardStravaEvent).AllowAnonymous().ExcludeFromDescription();
    }

    private static async Task<IResult> StravaCallback(HttpContext http, [FromServices] ExportService export, ILoggerFactory loggers,
        CancellationToken cancellationToken, string? code = null, string? state = null, string? scope = null, string? error = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            var completed = await export.CompleteAsync(ExportProviders.Strava, new CompleteExportConnectionRequest(code, state, scope, error), cancellationToken);
            return Results.LocalRedirect(WithResult(completed?.ReturnPath, "connected"));
        }
        catch (ExportFailure failure)
        {
            loggers.CreateLogger(typeof(ExportEndpoints)).LogInformation("Strava connection not completed: {Code}", failure.Code);
            // WithResult keeps only a local path, whatever the Export API sent.
            return Results.LocalRedirect(WithResult(failure.ReturnPath, failure.Code ?? "service_failed"));
        }
    }

    /// <summary>The return path (local only, else the account page) with the outcome for the page to show.</summary>
    internal static string WithResult(string? returnPath, string result)
    {
        var path = returnPath is { Length: > 0 } && returnPath.StartsWith('/') && !returnPath.StartsWith("//") && !returnPath.StartsWith("/\\")
            ? returnPath
            : ExportRoutes.AccountPage;
        return QueryHelpers.AddQueryString(path, ExportRoutes.ResultQuery, result);
    }

    private static async Task<IResult> ForwardStravaVerification(string key, HttpContext http, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        using var response = await clients.CreateClient(WebhookClient)
            .GetAsync($"api/export/webhooks/strava/{Uri.EscapeDataString(key)}{http.Request.QueryString}", cancellationToken);
        return await RelayAsync(response, cancellationToken);
    }

    private static async Task<IResult> ForwardStravaEvent(string key, HttpContext http, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        if (http.Request.ContentLength > MaximumWebhookBody) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaximumWebhookBody) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            buffer.Write(chunk, 0, read);
        }
        using var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentType = new("application/json");
        using var response = await clients.CreateClient(WebhookClient).PostAsync($"api/export/webhooks/strava/{Uri.EscapeDataString(key)}", content, cancellationToken);
        return await RelayAsync(response, cancellationToken);
    }

    private static async Task<IResult> RelayAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return body.Length == 0
            ? Results.StatusCode((int)response.StatusCode)
            : Results.Content(body, "application/json", statusCode: (int)response.StatusCode);
    }
}

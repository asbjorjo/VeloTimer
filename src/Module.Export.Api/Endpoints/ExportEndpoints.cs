using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Common;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Service;

namespace VeloTime.Module.Export.Api.Endpoints;

/// <summary>
/// The Export API (api/export-contract.md, docs/session-export-plan.md). <c>/me</c> routes act only on the token's
/// user: their own connections and their own exports, sent to their own connected account. The Strava webhook is
/// anonymous; it can only remove data (see <see cref="StravaWebhookService"/>).
/// </summary>
public static class ExportEndpoints
{
    public static void MapExportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/export");
        var me = api.MapGroup("/me").RequireAuthorization().WithTags(["Export"]);

        me.MapGet("/connections", ListConnections).WithName("ListOwnExportConnections")
            .WithSummary("List the export services that are set up and the signed-in rider's connection to each")
            .Produces(StatusCodes.Status401Unauthorized);
        me.MapPost("/connections/{provider}/authorize", Authorize).WithName("AuthorizeOwnExportConnection")
            .WithSummary("Start connecting a service: returns its consent page with a state bound to the signed-in rider (10 minutes)")
            .Produces(StatusCodes.Status401Unauthorized);
        me.MapPost("/connections/{provider}/complete", Complete).WithName("CompleteOwnExportConnection")
            .WithSummary("Finish connecting a service with the code and state its consent page returned")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .Produces(StatusCodes.Status401Unauthorized);
        me.MapDelete("/connections/{provider}", Disconnect).WithName("DeleteOwnExportConnection")
            .WithSummary("Disconnect a service: revokes the grant there, deletes the stored tokens and ends waiting exports")
            .Produces(StatusCodes.Status401Unauthorized);
        me.MapPut("/connections/{provider}/auto-export", SetAutoExport).WithName("SetOwnExportAutoExport")
            .WithSummary("Turn sending new sessions automatically once they close on or off (sessions that started earlier are not sent)")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status401Unauthorized);
        me.MapGet("/lap-points", ListLapPoints).WithName("ListOwnExportLapPoints")
            .WithSummary("List the facilities the signed-in rider saved lap points for (laps start at the lap line elsewhere)")
            .Produces(StatusCodes.Status401Unauthorized);
        me.MapPut("/lap-points/{facilityId:guid}", SaveLapPoints).WithName("SetOwnExportLapPoints")
            .WithSummary("Save the course points laps of the signed-in rider's exports start at for a facility; none for the lap line")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);
        me.MapPost("/sessions/{sessionId:guid}/exports", Queue).WithName("QueueOwnSessionExport")
            .WithSummary("Send an activity file of one of the signed-in rider's sessions to their connected service")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status401Unauthorized);
        me.MapGet("/sessions/{sessionId:guid}/exports", ListExports).WithName("ListOwnSessionExports")
            .WithSummary("List the signed-in rider's exports of a session, newest first (at most 20)")
            .Produces(StatusCodes.Status401Unauthorized);

        var webhooks = api.MapGroup("/webhooks").AllowAnonymous().WithTags(["ExportWebhooks"]);
        // {key} is the webhook verify token, part of the callback URL Strava was given, so a caller who doesn't know it
        // can't send events (Strava does not sign them).
        webhooks.MapGet("/strava/{key}", VerifyStrava).WithName("VerifyStravaWebhook")
            .WithSummary("Strava push subscription validation: echoes hub.challenge when the key and hub.verify_token match");
        webhooks.MapPost("/strava/{key}", ReceiveStrava).WithName("ReceiveStravaWebhook")
            .WithSummary("Strava push events: deauthorizations and deleted activities; 404 without the right key")
            .Produces(StatusCodes.Status404NotFound);
    }

    private static Ok<IReadOnlyList<ExportConnectionDTO>> NoStore(HttpContext http, IReadOnlyList<ExportConnectionDTO> value)
    {
        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(value);
    }

    private static async Task<Results<Ok<IReadOnlyList<ExportConnectionDTO>>, ForbidHttpResult>> ListConnections(
        ClaimsPrincipal user, HttpContext http, ExportConnectionService connections, CancellationToken cancellationToken) =>
        AdministrationAuthorization.UserId(user) is { } rider
            ? NoStore(http, await connections.ListAsync(rider, cancellationToken))
            : TypedResults.Forbid();

    private static Results<Ok<ExportAuthorizeDTO>, NotFound, ForbidHttpResult> Authorize(
        string provider, StartExportConnectionRequest request, ClaimsPrincipal user, ExportConnectionService connections)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        if (!connections.Configured(provider)) return TypedResults.NotFound();
        return TypedResults.Ok(new ExportAuthorizeDTO(connections.Authorize(rider, provider, request.ReturnPath).AbsoluteUri));
    }

    private static async Task<Results<Ok<ExportConnectionCompletedDTO>, ProblemHttpResult, NotFound, ForbidHttpResult>> Complete(
        string provider, CompleteExportConnectionRequest request, ClaimsPrincipal user, ExportConnectionService connections,
        CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        if (!connections.Configured(provider)) return TypedResults.NotFound();
        try
        {
            return TypedResults.Ok(await connections.CompleteAsync(rider, provider, request, cancellationToken));
        }
        catch (ExportConnectionException exception)
        {
            return Problem(exception.Error == ExportConnectionError.ServiceFailed ? StatusCodes.Status502BadGateway : StatusCodes.Status400BadRequest,
                Code(exception.Error), exception.Message, exception.ReturnPath);
        }
    }

    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> Disconnect(
        string provider, ClaimsPrincipal user, ExportConnectionService connections, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        return await connections.DisconnectAsync(rider, provider, cancellationToken) ? TypedResults.NoContent() : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<ExportConnectionDTO>, ProblemHttpResult, NotFound, ForbidHttpResult>> SetAutoExport(
        string provider, UpdateAutoExportRequest request, ClaimsPrincipal user, ExportConnectionService connections,
        CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        if (!connections.Configured(provider)) return TypedResults.NotFound();
        try
        {
            return await connections.SetAutoExportAsync(rider, provider, request, cancellationToken) is { } connection
                ? TypedResults.Ok(connection)
                : Problem(StatusCodes.Status409Conflict, "not_connected", "Connect the service on your account page first.");
        }
        catch (ExportConnectionException exception)
        {
            return Problem(StatusCodes.Status409Conflict, Code(exception.Error), exception.Message);
        }
        catch (ArgumentException exception)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid", exception.Message);
        }
    }

    private static async Task<Results<Ok<IReadOnlyList<ExportLapPointsDTO>>, ForbidHttpResult>> ListLapPoints(
        ClaimsPrincipal user, HttpContext http, ExportLapPointService lapPoints, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(await lapPoints.ListAsync(rider, cancellationToken));
    }

    private static async Task<Results<Ok<ExportLapPointsDTO>, ProblemHttpResult, ForbidHttpResult>> SaveLapPoints(
        Guid facilityId, UpdateExportLapPointsRequest request, ClaimsPrincipal user, ExportLapPointService lapPoints,
        CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        try
        {
            return TypedResults.Ok(await lapPoints.SaveAsync(rider, facilityId, request, cancellationToken));
        }
        catch (ArgumentException exception)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid", exception.Message);
        }
    }

    private static async Task<Results<Accepted<ExportJobDTO>, ProblemHttpResult, ForbidHttpResult>> Queue(
        Guid sessionId, QueueSessionExportRequest request, ClaimsPrincipal user, ExportJobService jobs, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        try
        {
            var job = await jobs.QueueAsync(rider, sessionId, request, cancellationToken);
            return TypedResults.Accepted($"/api/export/me/sessions/{sessionId:D}/exports", job);
        }
        catch (QueueExportException exception)
        {
            return exception.Error switch
            {
                QueueExportError.AlreadyExported => Problem(StatusCodes.Status409Conflict, "already_exported", exception.Message),
                QueueExportError.NotConnected => Problem(StatusCodes.Status409Conflict, "not_connected", exception.Message),
                _ => Problem(StatusCodes.Status400BadRequest, "invalid", exception.Message),
            };
        }
    }

    private static async Task<Results<Ok<IReadOnlyList<ExportJobDTO>>, ForbidHttpResult>> ListExports(
        Guid sessionId, ClaimsPrincipal user, HttpContext http, ExportJobService jobs, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(await jobs.ListAsync(rider, sessionId, cancellationToken));
    }

    private static Results<Ok<Dictionary<string, string>>, ForbidHttpResult> VerifyStrava(string key,
        [FromQuery(Name = "hub.mode")] string? mode, [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge, StravaWebhookService webhooks) =>
        webhooks.Accepts(key) && webhooks.Verify(mode, verifyToken, challenge) is { } echo
            ? TypedResults.Ok(new Dictionary<string, string> { ["hub.challenge"] = echo })
            : TypedResults.Forbid();

    private static async Task<Results<Ok, NotFound>> ReceiveStrava(string key, StravaWebhookEvent push, StravaWebhookService webhooks,
        CancellationToken cancellationToken)
    {
        if (!webhooks.Accepts(key)) return TypedResults.NotFound();
        // Strava retries events that are not answered 200 within 2 seconds; unknown events are acknowledged too.
        await webhooks.HandleAsync(push, cancellationToken);
        return TypedResults.Ok();
    }

    private static string Code(ExportConnectionError error) => error switch
    {
        ExportConnectionError.NotConfigured => "not_configured",
        ExportConnectionError.InvalidState => "invalid_state",
        ExportConnectionError.Declined => "declined",
        ExportConnectionError.ScopeMissing => "scope_missing",
        _ => "service_failed",
    };

    private static ProblemHttpResult Problem(int status, string code, string detail, string? returnPath = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        // Only after the state proved the connect is this rider's own, so the page they started from is not guessed.
        if (returnPath is not null) extensions["returnPath"] = returnPath;
        return TypedResults.Problem(statusCode: status, detail: detail, extensions: extensions);
    }
}

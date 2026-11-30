using System.Globalization;
using System.Net.ServerSentEvents;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// The signed-in rider's live session (docs/live-rider-feed-plan.md, api/rider-sessions-contract.md "Live"):
/// a Server-Sent Events stream of new samples and results, and a read of the live session for startup, reconnects
/// and clients that poll. Quantities use SI units and times UTC.
/// </summary>
internal static class RiderLiveEndpoints
{
    internal static void MapRiderLiveEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var live = endpoints.MapGroup("/me/live").RequireAuthorization().WithTags(["RiderLive"]);
        live.MapGet("", Stream).WithName("StreamOwnLiveSession")
            .WithSummary("Stream the signed-in rider's live session as Server-Sent Events (session, sample, entry, revised, heartbeat)")
            .WithDescription("Each event's data is JSON: session a RiderLiveSessionStateDTO, sample a RiderLiveSampleDTO, entry a "
                + "RiderLiveEntryDTO, revised a RiderLiveRevisedDTO. Sample and entry events carry their end time as the event id; "
                + "reconnect with Last-Event-ID to skip rows already received. The stream ends after a few hours; reconnect.")
            .Produces<string>(StatusCodes.Status200OK, "text/event-stream")
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status429TooManyRequests);
        live.MapGet("/session", GetSession).WithName("GetOwnLiveSession")
            .WithSummary("Get the signed-in rider's live session with its samples and results, optionally only those ending after since")
            .Produces<RiderLiveSessionDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status304NotModified)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static Results<ServerSentEventsResult<string>, ForbidHttpResult, StatusCodeHttpResult> Stream(
        ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, RiderLiveBroker broker,
        IOptions<RiderLiveOptions> options, IOptions<JsonOptions> json, Metrics metrics, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } rider) return TypedResults.Forbid();
        if (broker.TryOpen(rider, rider) is not { } subscription)
            return TypedResults.StatusCode(StatusCodes.Status429TooManyRequests);
        http.Response.Headers.CacheControl = "no-store";
        // Tell reverse proxies (nginx-style) not to buffer the stream.
        http.Response.Headers["X-Accel-Buffering"] = "no";
        var resume = DateTimeOffset.TryParse(http.Request.Headers["Last-Event-ID"].ToString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var after) ? after : (DateTimeOffset?)null;
        var stream = new RiderLiveStream(storage, rider, subscription, options.Value, json.Value.SerializerOptions, metrics, time);
        return TypedResults.ServerSentEvents(stream.RunAsync(resume, cancellationToken));
    }

    private static async Task<Results<Ok<RiderLiveSessionDTO>, NoContent, StatusCodeHttpResult, ForbidHttpResult>> GetSession(
        ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, IOptions<RiderLiveOptions> options,
        IOptions<JsonOptions> json, TimeProvider time, CancellationToken cancellationToken, DateTimeOffset? since = null)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        var live = await RiderLiveReader.ReadAsync(storage, rider, options.Value.SessionGap, time.GetUtcNow().UtcDateTime,
            since?.UtcDateTime, cancellationToken);
        if (live is null) return TypedResults.NoContent();

        var etag = new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(live, json.Value.SerializerOptions)))[..32]}\"");
        http.Response.Headers.ETag = etag.ToString();
        if (http.Request.Headers.IfNoneMatch.Any(value => EntityTagHeaderValue.TryParseList([value!], out var tags)
                && tags.Any(tag => tag.Compare(etag, useStrongComparison: false) || tag.Equals(EntityTagHeaderValue.Any))))
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        return TypedResults.Ok(live);
    }
}

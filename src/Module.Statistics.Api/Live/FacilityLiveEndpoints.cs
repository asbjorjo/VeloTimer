using System.Net;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Live;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// The public live stream of one facility (docs/live-rider-feed-plan.md "Facility stream",
/// api/rider-sessions-contract.md "Facility live stream"): every public rider on track, for track maps, screens and
/// apps. Named riders with exact times, so callers from outside the cluster sign in (<see cref="OutsideCallers"/>); the
/// WebUI relays it to info screens. Quantities use SI units and times UTC.
/// </summary>
internal static class FacilityLiveEndpoints
{
    internal static void MapFacilityLiveEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/public/facilities/{facilityId:guid}/live", Stream).RequireAuthorization(OutsideCallers.SignedInPolicy).WithTags(["FacilityLive"])
            .WithName("StreamPublicFacilityLive")
            .WithSummary("Stream the public riders on track at a facility as Server-Sent Events (snapshot, rider, left, sample, entry, revised, heartbeat)")
            .WithDescription("Each event's data is JSON: snapshot a FacilityLiveSnapshotDTO, rider a FacilityLiveRiderDTO, left a "
                + "FacilityLiveRiderLeftDTO, sample a FacilityLiveSampleDTO, entry a FacilityLiveEntryDTO, revised a "
                + "FacilityLiveRevisedDTO. The first event is a snapshot that replaces anything the client holds, so a reconnect "
                + "needs no Last-Event-ID. Only public profiles are included. The stream ends after a few hours; reconnect.")
            .Produces<string>(StatusCodes.Status200OK, "text/event-stream")
            .ProducesProblem(StatusCodes.Status402PaymentRequired)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status429TooManyRequests);

    private static async Task<Results<ServerSentEventsResult<string>, ProblemHttpResult, StatusCodeHttpResult>> Stream(
        Guid facilityId, HttpContext http, FacilityGate gate, FacilityLiveFeeds feeds, IOptions<RiderLiveOptions> options,
        Metrics metrics, TimeProvider time, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var scope = await gate.LiveScopeAsync(cancellationToken);
        if (!scope.Facilities.Allows(facilityId)) return FacilityInactive.Problem();
        if (scope.LiveTimingOff.Contains(facilityId)) return FacilityLiveTimingOff.Problem(facilityId);
        if (feeds.TryOpen(facilityId, ClientAddress(http)) is not { } viewer)
        {
            http.Response.Headers.RetryAfter = "30";
            return TypedResults.StatusCode(StatusCodes.Status429TooManyRequests);
        }
        // Closes the viewer even when the response never starts; disposing twice is harmless.
        http.Response.RegisterForDispose(viewer);
        // Tell reverse proxies (nginx-style) not to buffer the stream.
        http.Response.Headers["X-Accel-Buffering"] = "no";
        var user = http.User;
        return TypedResults.ServerSentEvents(RunAsync(viewer, async token =>
        {
            var current = await gate.RecheckLiveAsync(user, token);
            return current.Facilities.Allows(facilityId) && !current.LiveTimingOff.Contains(facilityId);
        }, options.Value, metrics, time, cancellationToken));
    }

    private static async IAsyncEnumerable<SseItem<string>> RunAsync(FacilityLiveViewer viewer,
        Func<CancellationToken, Task<bool>> stillShown, RiderLiveOptions options, Metrics metrics, TimeProvider time,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        metrics.LiveStreamOpened(Metrics.FacilityStream);
        try
        {
            var lastCheck = time.GetUtcNow();
            var lastSent = lastCheck;
            var deadline = lastCheck + options.MaxStreamDuration;
            while (time.GetUtcNow() < deadline)
            {
                var now = time.GetUtcNow();
                var untilCheck = lastCheck + options.FacilityRefreshInterval - now;
                var untilHeartbeat = lastSent + options.HeartbeatInterval - now;
                var wait = untilCheck < untilHeartbeat ? untilCheck : untilHeartbeat;
                if (await viewer.NextAsync(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, cancellationToken) is not { } events) yield break;
                // Before anything is written: a facility that switched live timing off sends nothing more.
                if (time.GetUtcNow() - lastCheck >= options.FacilityRefreshInterval)
                {
                    if (!await stillShown(cancellationToken)) yield break;
                    lastCheck = time.GetUtcNow();
                }
                if (events.Count == 0)
                {
                    if (time.GetUtcNow() - lastSent < options.HeartbeatInterval) continue;
                    events = [new SseItem<string>("{}", FacilityLiveEvents.Heartbeat)];
                }
                foreach (var item in events) yield return item;
                lastSent = time.GetUtcNow();
            }
        }
        finally
        {
            viewer.Dispose();
            metrics.LiveStreamClosed(Metrics.FacilityStream);
        }
    }

    /// <summary>The address the shared gateway saw: the last <c>X-Forwarded-For</c> entry (the one it appended), else the
    /// connection's.</summary>
    private static string ClientAddress(HttpContext http)
    {
        var last = http.Request.Headers["X-Forwarded-For"].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return IPAddress.TryParse(last, out var address) ? address.ToString() : http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }
}

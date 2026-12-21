using System.Globalization;
using System.Net.ServerSentEvents;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// Live sessions (docs/live-rider-feed-plan.md, api/rider-sessions-contract.md "Live"): a Server-Sent Events stream of
/// new samples and results, and a read of the live session for startup, reconnects and clients that poll. <c>/me</c>
/// is the signed-in rider's own; <c>/riders/{riderId}</c> is the same for the rider themself or a coach holding
/// <c>rider.view</c> on them, and <c>/coach/live</c> streams several such riders at once. Quantities use SI units and
/// times UTC.
/// </summary>
internal static class RiderLiveEndpoints
{
    private const string StreamDescription = "Each event's data is JSON: session a RiderLiveSessionStateDTO, sample a "
        + "RiderLiveSampleDTO, entry a RiderLiveEntryDTO, revised a RiderLiveRevisedDTO; every one carries the rider's id. "
        + "Sample and entry events carry their end time as the event id; reconnect with Last-Event-ID to skip rows already "
        + "received. The stream ends after a few hours; reconnect.";

    internal static void MapRiderLiveEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var live = endpoints.MapGroup("/me/live").RequireAuthorization().AllowPersonalToken().WithTags(["RiderLive"]);
        live.MapGet("", Stream).WithName("StreamOwnLiveSession")
            .WithSummary("Stream the signed-in rider's live session as Server-Sent Events (session, sample, entry, revised, heartbeat)")
            .WithDescription(StreamDescription)
            .Produces<string>(StatusCodes.Status200OK, "text/event-stream")
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status429TooManyRequests);
        live.MapGet("/session", GetSession).WithName("GetOwnLiveSession")
            .WithSummary("Get the signed-in rider's live session with its samples and results, optionally only those ending after since")
            .Produces<RiderLiveSessionDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status402PaymentRequired)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        endpoints.MapGet("/me/coached-riders", CoachedRiders).RequireAuthorization().AllowPersonalToken().AllowPersonalToken(PersonalTokenScopes.McpRead).WithTags(["RiderLive"])
            .WithName("ListCoachedRiders")
            .WithSummary("List the riders the signed-in user coaches (holds rider.view on), with their profile names, by name")
            .Produces<IReadOnlyList<RiderProfileDTO>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        var rider = endpoints.MapGroup("/riders/{riderId:guid}/live").RequireAuthorization().AllowPersonalToken().WithTags(["RiderLive"]);
        rider.MapGet("", StreamRider).WithName("StreamRiderLiveSession")
            .WithSummary("Stream a rider's live session as Server-Sent Events (the rider themself or their coach)")
            .WithDescription(StreamDescription + " The caller's rider.view grant is checked again every few minutes; the "
                + "stream ends when it is gone.")
            .Produces<string>(StatusCodes.Status200OK, "text/event-stream")
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status429TooManyRequests);
        rider.MapGet("/session", GetRiderSession).WithName("GetRiderLiveSession")
            .WithSummary("Get a rider's live session with its samples and results (the rider themself or their coach)")
            .Produces<RiderLiveSessionDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status402PaymentRequired)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            // The MCP server's get_live_session reads this one; the streams stay live:read only.
            .AllowPersonalToken(PersonalTokenScopes.McpRead);

        endpoints.MapGet("/coach/live", StreamSquad).RequireAuthorization().AllowPersonalToken().WithTags(["RiderLive"]).WithName("StreamSquadLiveSessions")
            .WithSummary($"Stream the live sessions of up to {RiderLiveOptions.MaxSquadRiders} riders the caller coaches as one Server-Sent Events stream")
            .WithDescription("riders is a comma-separated list of rider ids; the caller needs rider.view on each. " + StreamDescription
                + " Grants are checked again every few minutes; the stream ends when one is gone.")
            .Produces<string>(StatusCodes.Status200OK, "text/event-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status429TooManyRequests);
    }

    private static Results<ServerSentEventsResult<string>, ForbidHttpResult, StatusCodeHttpResult> Stream(
        ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, RiderLiveBroker broker,
        IOptions<RiderLiveOptions> options, IOptions<JsonOptions> json, Metrics metrics, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } rider) return TypedResults.Forbid();
        return Open([rider], rider, coach: false, null, http, storage, gate, broker, options, json, metrics, time, cancellationToken);
    }

    private static async Task<Results<ServerSentEventsResult<string>, ForbidHttpResult, StatusCodeHttpResult>> StreamRider(
        Guid riderId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        FacilityGate gate, RiderLiveBroker broker, IOptions<RiderLiveOptions> options, IOptions<JsonOptions> json, Metrics metrics, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } caller) return TypedResults.Forbid();
        if (!await MayViewAllAsync([riderId], user, caller, access.GetAsync, cancellationToken)) return TypedResults.Forbid();
        // The rider watching themself here is an own stream; anyone else's is a coach stream that re-checks the grant.
        var coach = caller != riderId;
        return Open([riderId], caller, coach, coach ? Recheck([riderId], user, caller, access) : null, http, storage, gate, broker,
            options, json, metrics, time, cancellationToken);
    }

    private static async Task<Results<ServerSentEventsResult<string>, ProblemHttpResult, ForbidHttpResult, StatusCodeHttpResult>> StreamSquad(
        ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate,
        RiderLiveBroker broker, IOptions<RiderLiveOptions> options, IOptions<JsonOptions> json, Metrics metrics, TimeProvider time,
        CancellationToken cancellationToken, string? riders = null)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } caller) return TypedResults.Forbid();
        if (ParseRiders(riders) is not { } ids)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Pass riders as 1-{RiderLiveOptions.MaxSquadRiders} comma-separated rider ids.");
        if (!await MayViewAllAsync(ids, user, caller, access.GetAsync, cancellationToken)) return TypedResults.Forbid();
        var result = Open(ids, caller, coach: true, Recheck(ids, user, caller, access), http, storage, gate, broker, options, json,
            metrics, time, cancellationToken);
        return result.Result switch
        {
            ServerSentEventsResult<string> stream => stream,
            StatusCodeHttpResult status => status,
            _ => TypedResults.Forbid()
        };
    }

    private static Results<ServerSentEventsResult<string>, ForbidHttpResult, StatusCodeHttpResult> Open(
        IReadOnlyList<Guid> riders, Guid caller, bool coach, Func<CancellationToken, Task<bool>>? stillAllowed, HttpContext http,
        StatisticsDbContext storage, FacilityGate gate, RiderLiveBroker broker, IOptions<RiderLiveOptions> options, IOptions<JsonOptions> json,
        Metrics metrics, TimeProvider time, CancellationToken cancellationToken)
    {
        if (broker.TryOpen(riders, caller, coach) is not { } subscription)
            return TypedResults.StatusCode(StatusCodes.Status429TooManyRequests);
        http.Response.Headers.CacheControl = "no-store";
        // Tell reverse proxies (nginx-style) not to buffer the stream.
        http.Response.Headers["X-Accel-Buffering"] = "no";
        var resume = DateTimeOffset.TryParse(http.Request.Headers["Last-Event-ID"].ToString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var after) ? after : (DateTimeOffset?)null;
        var user = http.User;
        stillAllowed = WhileTokenValid(http, stillAllowed);
        var stream = new RiderLiveStream(storage, token => gate.RecheckLiveAsync(user, token), riders, subscription, options.Value,
            json.Value.SerializerOptions, metrics, time, stillAllowed);
        return TypedResults.ServerSentEvents(stream.RunAsync(resume, cancellationToken));
    }

    /// <summary>The riders the caller may follow on coach streams; one without a statistics profile has an empty name.</summary>
    private static async Task<Results<Ok<IReadOnlyList<RiderProfileDTO>>, ForbidHttpResult>> CoachedRiders(
        ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is null) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        var ids = (await access.GetAsync(user, cancellationToken)).CoachedRiders();
        var profiles = await storage.Set<VeloTime.Module.Statistics.Model.StatsProfile>().AsNoTracking()
            .Where(p => ids.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, p => p, cancellationToken);
        IReadOnlyList<RiderProfileDTO> riders = ids
            .Select(id => profiles.TryGetValue(id, out var profile)
                ? new RiderProfileDTO(id, profile.ProfileName, profile.IsPublic)
                : new RiderProfileDTO(id, "", false))
            .OrderBy(r => r.ProfileName.Length == 0).ThenBy(r => r.ProfileName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.UserId)
            .ToList();
        return TypedResults.Ok(riders);
    }

    /// <summary>
    /// A stream opened with a personal access token also re-checks the token, so revoking it ends the stream (at the
    /// next grant re-check). Keycloak tokens need nothing extra: own streams end with the stream, coach streams with
    /// the token's expiry on the grant re-check.
    /// </summary>
    private static Func<CancellationToken, Task<bool>>? WhileTokenValid(HttpContext http, Func<CancellationToken, Task<bool>>? stillAllowed)
    {
        if (!PersonalTokenAuthentication.IsPersonalToken(http.User) || PersonalTokenAuthentication.BearerValue(http.Request) is not { } token)
            return stillAllowed;
        var tokens = http.RequestServices.GetRequiredService<IPersonalTokenResolver>();
        return async cancellationToken =>
        {
            try
            {
                if (await tokens.ResolveAsync(token, cancellationToken) is null) return false;
            }
            catch (PersonalTokenUnavailableException)
            {
                // Access is briefly unreachable: keep streaming and check again next time.
            }
            return stillAllowed is null || await stillAllowed(cancellationToken);
        };
    }

    private static Func<CancellationToken, Task<bool>> Recheck(IReadOnlyList<Guid> riders, ClaimsPrincipal user, Guid caller,
        IAccessSnapshotResolver access) =>
        cancellationToken => MayViewAllAsync(riders, user, caller, access.RecheckAsync, cancellationToken);

    /// <summary>
    /// Whether the caller may read every one of <paramref name="riders"/>: themself, or a <c>rider.view</c> grant on
    /// exactly that rider (the same rule as the <c>/riders/{riderId}</c> session reads).
    /// </summary>
    private static async Task<bool> MayViewAllAsync(IReadOnlyCollection<Guid> riders, ClaimsPrincipal user, Guid caller,
        Func<ClaimsPrincipal, CancellationToken, Task<AccessSnapshotDTO>> snapshot, CancellationToken cancellationToken)
    {
        if (riders.All(r => r == caller)) return true;
        var grants = await snapshot(user, cancellationToken);
        return riders.All(r => r == caller || grants.HasGrantOn(AccessPermissions.RiderView, AccessScope.Rider(r)));
    }

    /// <summary>The distinct rider ids in a comma-separated list, or null when it is empty, malformed or too long.</summary>
    internal static IReadOnlyList<Guid>? ParseRiders(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var ids = new List<Guid>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Guid.TryParse(part, out var id) || id == Guid.Empty) return null;
            if (!ids.Contains(id)) ids.Add(id);
        }
        return ids.Count is > 0 and <= RiderLiveOptions.MaxSquadRiders ? ids : null;
    }

    private static async Task<Results<Ok<RiderLiveSessionDTO>, NoContent, StatusCodeHttpResult, ProblemHttpResult, ForbidHttpResult>> GetSession(
        ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, IOptions<RiderLiveOptions> options,
        IOptions<JsonOptions> json, TimeProvider time, CancellationToken cancellationToken, DateTimeOffset? since = null)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } rider) return TypedResults.Forbid();
        return await ReadAsync(rider, http, storage, await gate.LiveScopeAsync(cancellationToken), options, json, time, since, cancellationToken);
    }

    private static async Task<Results<Ok<RiderLiveSessionDTO>, NoContent, StatusCodeHttpResult, ProblemHttpResult, ForbidHttpResult>> GetRiderSession(
        Guid riderId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        FacilityGate gate, IOptions<RiderLiveOptions> options, IOptions<JsonOptions> json, TimeProvider time,
        CancellationToken cancellationToken, DateTimeOffset? since = null)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } caller
            || !await MayViewAllAsync([riderId], user, caller, access.GetAsync, cancellationToken))
            return TypedResults.Forbid();
        return await ReadAsync(riderId, http, storage, await gate.LiveScopeAsync(cancellationToken), options, json, time, since, cancellationToken);
    }

    private static async Task<Results<Ok<RiderLiveSessionDTO>, NoContent, StatusCodeHttpResult, ProblemHttpResult, ForbidHttpResult>> ReadAsync(
        Guid rider, HttpContext http, StatisticsDbContext storage, LiveScope scope, IOptions<RiderLiveOptions> options,
        IOptions<JsonOptions> json, TimeProvider time, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var read = await RiderLiveReader.ReadAsync(storage, rider, scope, time.GetUtcNow().UtcDateTime,
            since?.UtcDateTime, cancellationToken);
        // A live session at a facility without Website in effect answers 402, and one at a facility with live timing
        // switched off 403, not "no live session".
        switch (read.Block)
        {
            case RiderLiveBlock.FacilityInactive: return FacilityInactive.Problem();
            case RiderLiveBlock.LiveTimingOff: return FacilityLiveTimingOff.Problem(read.FacilityId!.Value);
        }
        if (read.Live is not { } live) return TypedResults.NoContent();

        var etag = new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(live, json.Value.SerializerOptions)))[..32]}\"");
        http.Response.Headers.ETag = etag.ToString();
        if (http.Request.Headers.IfNoneMatch.Any(value => EntityTagHeaderValue.TryParseList([value!], out var tags)
                && tags.Any(tag => tag.Compare(etag, useStrongComparison: false) || tag.Equals(EntityTagHeaderValue.Any))))
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        return TypedResults.Ok(live);
    }
}

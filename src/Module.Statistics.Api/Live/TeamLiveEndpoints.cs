using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// A riding team's effort while it is ridden, for whoever stands at the track (docs/team-pursuit-plan.md phase 4). Open to the people in the
/// team, as the pacing afterwards is: a coach of the team needs no grant on its riders, and sees only what they ride together.
/// </summary>
internal static class TeamLiveEndpoints
{
    internal static void MapTeamLiveEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/teams/{teamId:guid}/live", Stream).RequireAuthorization().WithTags(["TeamEfforts"]).WithName("StreamTeamLive")
            .WithSummary("Stream what a riding team rides together, as it is ridden, as Server-Sent Events (anyone in the team)")
            .WithDescription("Each team event's data is a TeamLiveDTO that replaces the one before; heartbeat is empty. Without start the effort begins where "
                + "the riders got into a line. The stream ends after a few hours, and when the team's riders change; reconnect.")
            .Produces<string>(StatusCodes.Status200OK, "text/event-stream")
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

    private static async Task<Results<ServerSentEventsResult<string>, NotFound, UnauthorizedHttpResult, ValidationProblem, StatusCodeHttpResult, ProblemHttpResult>> Stream(
        Guid teamId, int? metres, DateTimeOffset? start, ClaimsPrincipal user, HttpContext http, IRidingTeamReader teams,
        StatisticsDbContext storage, FacilityGate gate, RiderLiveBroker broker, IOptions<RiderLiveOptions> options, IOptions<JsonOptions> json, Metrics metrics,
        TimeProvider time, ILogger<IRidingTeamReader> logger, CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } caller) return TypedResults.Unauthorized();
        var distance = metres ?? TeamEffortLimits.Distances[0];
        if (!TeamEffortLimits.Distances.Contains(distance)) return TeamEffortEndpoints.WrongDistance($"{TeamEffortLimits.Distances[0]} m");
        var (team, unavailable) = await TeamEffortEndpoints.TeamAsync(teams, teamId, logger, cancellationToken);
        if (unavailable is not null) return unavailable;
        if (team is null) return TypedResults.NotFound();
        var riders = team.People.Where(p => p.Role == RidingTeamRoles.Rider).Select(p => p.UserId).ToList();
        if (broker.TryOpen(riders, caller, coach: true) is not { } subscription) return TypedResults.StatusCode(StatusCodes.Status429TooManyRequests);

        // Closes the subscription even when the response never starts; disposing twice is harmless.
        http.Response.RegisterForDispose(subscription);
        http.Response.Headers.CacheControl = "no-store";
        // Tell reverse proxies (nginx-style) not to buffer the stream.
        http.Response.Headers["X-Accel-Buffering"] = "no";
        var stream = new TeamLiveStream(team,
            async token => await TeamLiveReader.ReadAsync(storage, gate, await gate.RecheckLiveAsync(user, token), team, time.GetUtcNow().UtcDateTime, distance,
                start?.UtcDateTime, token),
            RecheckAsync, subscription, options.Value, json.Value.SerializerOptions, metrics, time);
        return TypedResults.ServerSentEvents(stream.RunAsync(cancellationToken));

        async Task<RidingTeamDTO?> RecheckAsync(CancellationToken token)
        {
            try { return await teams.GetAsync(teamId, token); }
            // The caller's token ran out: the client comes back with a new one.
            catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized) { return null; }
        }
    }
}

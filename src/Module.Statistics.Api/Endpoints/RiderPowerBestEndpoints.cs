using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A rider's best average power per duration over their sessions (api/device-recording-contract.md "Power bests"), read
/// from the bests stored per session (<see cref="SessionPower"/>). The rider themself or a coach with <c>rider.view</c>
/// reads; like all device data it is not open to personal access tokens, so the MCP server never sees it.
/// </summary>
internal static class RiderPowerBestEndpoints
{
    /// <summary>The most sessions read, newest first.</summary>
    internal const int MaxSessions = 200;

    internal static void MapRiderPowerBestEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/me").RequireAuthorization().WithTags(["RiderSessions"])
            .MapGet("/power-bests", Get).WithName("GetOwnPowerBests")
            .WithSummary($"Get the signed-in rider's best average power per duration and per session, from their device recordings (the latest {MaxSessions} sessions with power, optionally overlapping [from, to))")
            .Produces<RiderPowerBestsDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        // Not on the /riders/{riderId} group of RiderPersonalBestEndpoints: that group accepts mcp:read personal tokens.
        endpoints.MapGroup("/riders/{riderId:guid}").RequireAuthorization().WithTags(["RiderSessions"])
            .MapGet("/power-bests", RiderGet).WithName("GetRiderPowerBests")
            .WithSummary("Get a rider's best average power per duration and per session (the rider themself or their coach; not open to personal access tokens)")
            .Produces<RiderPowerBestsDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Results<Ok<RiderPowerBestsDTO>, ProblemHttpResult, ForbidHttpResult>> Get(ClaimsPrincipal user, HttpContext http,
        StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await BestsOf(rider, await gate.ScopeAsync(cancellationToken), from, to, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderPowerBestsDTO>, ProblemHttpResult, ForbidHttpResult>> RiderGet(Guid riderId, ClaimsPrincipal user,
        HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken,
        DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await BestsOf(riderId, await gate.ScopeAsync(cancellationToken), from, to, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderPowerBestsDTO>, ProblemHttpResult, ForbidHttpResult>> BestsOf(Guid rider, FacilityScope scope,
        DateTimeOffset? from, DateTimeOffset? to, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (from >= to) return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Use from before to.");

        // Stored per session when its recordings or window change (SessionPowerBests); the device records are not read here.
        var stored = storage.Set<SessionPower>().AsNoTracking().Where(p => p.UserId == rider && p.Durations.Length > 0);
        var sessions = await RiderSessionEndpoints.Owned(storage, rider, scope).Overlapping(from, to)
            .Join(stored, s => s.Id, p => p.SessionId, (s, p) => new { s.Id, s.FacilityId, s.TimeStart, Power = p })
            .OrderByDescending(s => s.TimeStart).ThenBy(s => s.Id)
            .Take(MaxSessions + 1)
            .ToListAsync(cancellationToken);
        var truncated = sessions.Count > MaxSessions;
        if (truncated) sessions.RemoveAt(MaxSessions);

        var perSession = sessions
            .Select(s => new RiderSessionPowerDTO(s.Id, s.FacilityId, RiderSessionEndpoints.Utc(s.TimeStart), s.Power.Durations
                .Select((seconds, i) => new DevicePowerBestDTO(TimeSpan.FromSeconds(seconds), s.Power.Watts[i], RiderSessionEndpoints.Utc(s.Power.Starts[i])))
                .ToList()))
            .ToList();
        var bests = perSession.SelectMany(s => s.Bests.Select(b => new RiderPowerBestDTO(b.Duration, b.Power, b.Start, s.SessionId, s.FacilityId)))
            .GroupBy(b => b.Duration).OrderBy(g => g.Key)
            .Select(g => g.OrderByDescending(b => b.Power).ThenBy(b => b.Start).First()).ToList();
        return TypedResults.Ok(new RiderPowerBestsDTO(bests, perSession, truncated));
    }

    internal static IReadOnlyList<DevicePowerBestDTO> Dtos(PowerBests power) =>
        power.Compute().Select(b => new DevicePowerBestDTO(b.Duration, b.Watts, RiderSessionEndpoints.Utc(b.Start))).ToList();
}

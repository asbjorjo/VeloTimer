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
/// A rider's best average power per duration over their sessions (api/device-recording-contract.md "Power bests"), worked
/// out on every read from the stored device records inside the sessions. The rider themself or a coach with <c>rider.view</c>
/// reads; like all device data it is not open to personal access tokens, so the MCP server never sees it.
/// </summary>
internal static class RiderPowerBestEndpoints
{
    /// <summary>The most sessions read, newest first: about a million recorded seconds.</summary>
    internal const int MaxSessions = 200;
    /// <summary>Sessions whose recordings are held in memory at once.</summary>
    private const int SessionBatch = 20;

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

        // Uploads in order: where recordings overlap, the latest upload with power wins (as on the session page).
        var recordings = await storage.Set<DeviceRecording>().AsNoTracking()
            .Where(r => r.UserId == rider && r.Data!.Power != null)
            .OrderBy(r => r.UploadedAt).ThenBy(r => r.Id)
            .Select(r => new { r.Id, r.TimeStart, r.TimeEnd }).ToListAsync(cancellationToken);
        if (recordings.Count == 0) return TypedResults.Ok(new RiderPowerBestsDTO([], [], false));

        var candidates = (await RiderSessionEndpoints.Owned(storage, rider, scope).Overlapping(from, to)
                .Where(s => storage.Set<DeviceRecording>().Any(r => r.UserId == rider && r.Data!.Power != null
                    && r.TimeStart <= s.TimeEnd && r.TimeEnd >= s.TimeStart))
                .OrderByDescending(s => s.TimeStart).ThenBy(s => s.Id)
                .Select(s => new { s.Id, s.FacilityId, s.TimeStart, s.TimeEnd })
                .ToListAsync(cancellationToken))
            .Select(s => (Session: s, Recordings: recordings.Index()
                .Where(r => r.Item.TimeStart <= s.TimeEnd && r.Item.TimeEnd >= s.TimeStart).ToList()));

        // A recording spanning a session may have no power in it, so sessions are read, newest first and a few at a time,
        // until there are enough. Only the watts per second of each session are kept.
        var perSession = new List<RiderSessionPowerDTO>();
        var read = 0;
        foreach (var batch in candidates.Chunk(SessionBatch))
        {
            if (read > MaxSessions) break;
            var ids = batch.SelectMany(c => c.Recordings.Select(r => r.Item.Id)).Distinct().ToList();
            var records = (await storage.Set<DeviceRecordingData>().AsNoTracking().Where(d => ids.Contains(d.RecordingId))
                .ToListAsync(cancellationToken)).ToDictionary(d => d.RecordingId, d => d.Records());
            foreach (var (session, uploads) in batch)
            {
                var power = new PowerBests();
                var any = false;
                foreach (var (upload, recording) in uploads)
                    foreach (var record in records.GetValueOrDefault(recording.Id) ?? [])
                        if (record.Power is { } watts && record.Time >= session.TimeStart && record.Time <= session.TimeEnd)
                        {
                            any = true;
                            power.Add(record.Time, watts, upload);
                        }
                if (!any || ++read > MaxSessions) continue;
                if (Dtos(power) is { Count: > 0 } best)
                    perSession.Add(new(session.Id, session.FacilityId, RiderSessionEndpoints.Utc(session.TimeStart), best));
            }
        }
        var bests = perSession.SelectMany(s => s.Bests.Select(b => new RiderPowerBestDTO(b.Duration, b.Power, b.Start, s.SessionId, s.FacilityId)))
            .GroupBy(b => b.Duration).OrderBy(g => g.Key)
            .Select(g => g.OrderByDescending(b => b.Power).ThenBy(b => b.Start).First()).ToList();
        return TypedResults.Ok(new RiderPowerBestsDTO(bests, perSession, read > MaxSessions));
    }

    internal static IReadOnlyList<DevicePowerBestDTO> Dtos(PowerBests power) =>
        power.Compute().Select(b => new DevicePowerBestDTO(b.Duration, b.Watts, RiderSessionEndpoints.Utc(b.Start))).ToList();
}

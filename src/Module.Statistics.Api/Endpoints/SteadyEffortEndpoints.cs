using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// The steady efforts of a session and their drag area (api/device-recording-contract.md "Steady efforts"), worked out on every
/// read. The rider themself or a coach with <c>rider.view</c> reads; the rider's weight is only ever returned to the rider,
/// and a coach's figures are worked out with a rounded one.
/// Like all device data it is not open to personal access tokens, and nothing about other riders but their number leaves here.
/// </summary>
internal static class SteadyEffortEndpoints
{
    /// <summary>A coach's figures use the weight rounded to this (kg). Everything else that goes into them is known to the coach, so
    /// with the exact weight a few efforts would give it away; this moves CdA by about 1 % at most.</summary>
    internal const double CoachMassStep = 10;

    internal static void MapSteadyEffortEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization().WithTags(["RiderSessions"]);
        me.MapGet("/sessions/{id:guid}/steady-efforts", Get).WithName("GetOwnSessionSteadyEfforts")
            .WithSummary("Get the stretches of steady speed and power in one of the signed-in rider's sessions with a device recording, and the drag area (CdA) worked out for each")
            .Produces<SessionSteadyEffortsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        me.MapPut("/sessions/{id:guid}/total-mass", SaveMass).WithName("SaveOwnSessionTotalMass")
            .WithSummary($"Set what the signed-in rider weighs with bike and kit ({SaveTotalMassRequest.Min}-{SaveTotalMassRequest.Max} kg) from this session on; null removes every weight they entered. Only the rider can read it")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
        // Not on the /riders/{riderId} group of RiderSessionEndpoints: that group accepts mcp:read personal tokens.
        endpoints.MapGroup("/riders/{riderId:guid}/riding-sessions").RequireAuthorization().WithTags(["RiderSessions"])
            .MapGet("{id:guid}/steady-efforts", RiderGet).WithName("GetRiderSessionSteadyEfforts")
            .WithSummary("Get the steady stretches of one of a rider's sessions and their drag area, without the rider's weight (the rider themself or their coach; not open to personal access tokens)")
            .Produces<SessionSteadyEffortsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
    }

    private static async Task<Results<Ok<SessionSteadyEffortsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> Get(
        Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await EffortsOf(rider, showMass: true, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<SessionSteadyEffortsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderGet(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        FacilityGate gate, CancellationToken cancellationToken) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await EffortsOf(riderId, showMass: false, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<NoContent, NotFound, ValidationProblem, ForbidHttpResult>> SaveMass(
        Guid id, SaveTotalMassRequest request, ClaimsPrincipal user, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } rider) return TypedResults.Forbid();
        if (!SaveTotalMassRequest.IsValid(request.TotalMass))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["totalMass"] = [$"Enter {SaveTotalMassRequest.Min} to {SaveTotalMassRequest.Max} kg, or leave it empty."]
            });
        if (await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            is not { } session)
            return TypedResults.NotFound();

        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var entered = storage.Set<RiderTotalMass>().Where(m => m.UserId == rider);
        if (request.TotalMass is { } kilograms)
        {
            await entered.Where(m => m.ValidFrom >= session.TimeStart && m.ValidFrom <= session.TimeEnd).ExecuteDeleteAsync(cancellationToken);
            storage.Add(new RiderTotalMass { UserId = rider, ValidFrom = session.TimeStart, Kilograms = kilograms });
            await storage.SaveChangesAsync(cancellationToken);
        }
        else await entered.ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<SessionSteadyEffortsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> EffortsOf(
        Guid rider, bool showMass, FacilityScope scope, Guid id, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            is not { } session)
            return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();

        var mass = await MassAsync(storage, rider, session, cancellationToken);
        if (!showMass && mass is { } exact) mass = Math.Round(exact / CoachMassStep, MidpointRounding.AwayFromZero) * CoachMassStep;
        SessionSteadyEffortsDTO Answer(IReadOnlyList<SteadyEffortDTO> efforts, string? none, string? missing) => new(efforts, none, missing,
            showMass ? mass : null, SteadyEfforts.RollingResistance, SteadyEfforts.DrivetrainEfficiency);

        if (session.SportType != SportType.TrackCycling) return TypedResults.Ok(Answer([], null, null));
        var recordings = await DeviceRecordingEndpoints.OverlappingAsync(storage, rider, session, cancellationToken);
        if (recordings.Count == 0) return TypedResults.Ok(Answer([], null, null));
        var data = await DeviceRecordingEndpoints.CalibrateAsync(storage, session, recordings, cancellationToken);
        if (!data.Records.Values.Any(r => r.Any(s => s.Power is not null))) return TypedResults.Ok(Answer([], null, null));

        var hours = await HoursAsync(storage, session.FacilityId, session.TimeStart, session.TimeEnd, cancellationToken);
        var outdoor = hours.Values.Any(h => h.Environment == "Outdoor");
        var (intervals, traffic) = await IntervalsAsync(storage, rider, session, cancellationToken);
        var dernies = await DerniesAsync(storage, session.FacilityId, session.TimeStart, session.TimeEnd, cancellationToken);

        var (efforts, none) = SteadyEfforts.Find(intervals,
            data.Recordings.Select(r => new SteadyRecording(
                data.Records[r.Recording.Id],
                r.Result.OffsetSeconds)).ToList(),
            data.LapMetres ?? DeviceCalibration.DefaultLapMetres, mass, time => outdoor ? null : Density(hours, time),
            dernies);
        // An hour without density leaves out its own efforts only; those say so with a null AirDensity.
        var dense = efforts.Count > 0 ? efforts.Any(e => e.AirDensity is not null) : hours.Values.Any(h => h.AirDensity is not null);
        var missing = outdoor ? DragAreaMissingReasons.Outdoor
            : !dense ? DragAreaMissingReasons.AirDensity
            : mass is null ? DragAreaMissingReasons.TotalMass : null;
        return TypedResults.Ok(Answer(efforts.Select(e => new SteadyEffortDTO(RiderSessionEndpoints.Utc(e.Start), RiderSessionEndpoints.Utc(e.End),
                e.Laps, e.DistanceMetres, e.Speed, e.Power, e.Drafting, traffic.Riders(e.Start, e.End), e.AirDensity,
                e.AirDensity is not null && hours.Values.Any(h => h.AirDensityEstimated && h.HourStart < e.End.AddHours(1) && h.HourStart > e.Start.AddHours(-1)),
                Rounded(e.DragArea), Rounded(e.DragAreaLapMin), Rounded(e.DragAreaLapMax))).ToList(),
            none switch
            {
                null => null,
                NoSteadyEffort.NoLaps => NoSteadyEffortReasons.NoLaps,
                NoSteadyEffort.Traffic => NoSteadyEffortReasons.Traffic,
                NoSteadyEffort.HighLine => NoSteadyEffortReasons.HighLine,
                NoSteadyEffort.Derny => NoSteadyEffortReasons.Derny,
                _ => NoSteadyEffortReasons.Uneven,
            }, missing));

        // The method carries no more decimals.
        static double? Rounded(double? area) => area is { } value ? Math.Round(value, 3) : null;
    }

    /// <summary>The weight entered for the session or the latest one before it, else the first one entered after it.</summary>
    private static async Task<double?> MassAsync(StatisticsDbContext storage, Guid rider, RidingSession session, CancellationToken cancellationToken)
    {
        var entered = await storage.Set<RiderTotalMass>().AsNoTracking().Where(m => m.UserId == rider).OrderBy(m => m.ValidFrom)
            .ToListAsync(cancellationToken);
        return (entered.LastOrDefault(m => m.ValidFrom <= session.TimeEnd) ?? entered.FirstOrDefault())?.Kilograms;
    }

    /// <summary>When a derny was on the track, read by the loops or entered by an admin by hand.</summary>
    internal static async Task<IReadOnlyList<(DateTime Start, DateTime End)>> DerniesAsync(StatisticsDbContext storage, Guid facilityId, DateTime start,
        DateTime end, CancellationToken cancellationToken) =>
        (await storage.Set<DernyPresence>().AsNoTracking()
            .Where(p => p.FacilityId == facilityId && p.TimeStart <= end && p.TimeEnd >= start)
            .Select(p => new { p.TimeStart, p.TimeEnd })
            .Concat(storage.Set<LeaderboardExclusion>().AsNoTracking()
                .Where(p => p.FacilityId == facilityId && p.Kind == LeaderboardExclusionKind.Derny && p.StartsAtUtc < end && p.EndsAtUtc > start)
                .Select(p => new { TimeStart = p.StartsAtUtc, TimeEnd = p.EndsAtUtc }))
            .ToListAsync(cancellationToken)).Select(p => (p.TimeStart, p.TimeEnd)).ToList();

    internal static async Task<Dictionary<DateTime, FacilityConditionsHour>> HoursAsync(StatisticsDbContext storage, Guid facilityId, DateTime start,
        DateTime end, CancellationToken cancellationToken)
    {
        var (from, to) = (Hour(start), Hour(end).AddHours(1));
        return await storage.Set<FacilityConditionsHour>().AsNoTracking()
            .Where(h => h.FacilityId == facilityId && h.HourStart >= from && h.HourStart <= to)
            .ToDictionaryAsync(h => DateTime.SpecifyKind(h.HourStart, DateTimeKind.Utc), cancellationToken);
    }

    private static DateTime Hour(DateTime time) => new(time.Ticks - time.Ticks % TimeSpan.TicksPerHour, DateTimeKind.Utc);

    /// <summary>The air density between the hours either side, or of the one that is known.</summary>
    internal static double? Density(Dictionary<DateTime, FacilityConditionsHour> hours, DateTime time)
    {
        var hour = Hour(time);
        var before = hours.GetValueOrDefault(hour)?.AirDensity;
        var after = hours.GetValueOrDefault(hour.AddHours(1))?.AirDensity;
        return before is { } a && after is { } b ? a + (b - a) * (time - hour).TotalHours : before ?? after;
    }

    /// <summary>The session's samples, marked where another transponder passed the same loop just ahead, and the other traffic.</summary>
    private static async Task<(List<SteadyInterval> Intervals, TrackTraffic Traffic)> IntervalsAsync(StatisticsDbContext storage, Guid rider,
        RidingSession session, CancellationToken cancellationToken)
    {
        var (start, end) = (session.TimeStart, session.TimeEnd);
        var rows = await storage.OwnSamples(session)
            .OrderBy(s => s.TimeStart).ThenBy(s => s.Id).Take(RiderSessionSets.MaxSamples)
            .Select(s => new { s.TimeStart, s.TimeEnd, s.Distance, s.CoursePointStartId, s.CoursePointEndId, s.StartPassingId })
            .ToListAsync(cancellationToken);
        var facts = storage.Set<PassingFact>().AsNoTracking();
        var loops = await facts.Where(p => p.TransponderId == session.TransponderId && p.Time >= start && p.Time <= end)
            .Select(p => new { p.PassingId, p.TimingPointId }).ToDictionaryAsync(p => p.PassingId, p => p.TimingPointId, cancellationToken);

        // The rider's other transponders are not somebody else.
        var own = await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All)
            .Where(s => s.TimeStart <= end && s.TimeEnd >= start).Select(s => s.TransponderId).Distinct().ToListAsync(cancellationToken);
        var points = loops.Values.Distinct().ToList();
        var from = start.AddSeconds(-SteadyEfforts.ShelterSeconds);
        var others = await facts.Where(p => p.Time >= from && p.Time <= end && points.Contains(p.TimingPointId) && !own.Contains(p.TransponderId))
            .Select(p => new { p.TimingPointId, p.Time, p.TransponderId }).ToListAsync(cancellationToken);
        var traffic = new TrackTraffic(others.Select(p => (p.TimingPointId, p.Time, p.TransponderId)));
        return (rows.Select(s => new SteadyInterval(s.TimeStart, s.TimeEnd, s.Distance, s.CoursePointStartId, s.CoursePointEndId,
            loops.TryGetValue(s.StartPassingId, out var loop) && traffic.JustAhead(loop, s.TimeStart))).ToList(), traffic);
    }
}

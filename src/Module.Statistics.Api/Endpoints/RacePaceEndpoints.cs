using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Service.Pacing;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>What the race is, besides its air (api/race-pace-contract.md).</summary>
public sealed class RacePaceQuery
{
    internal const int MaxEntries = 20;

    /// <summary><c>Standing</c> or <c>Flying</c>; left out, the one the rider has efforts for, standing first.</summary>
    [FromQuery(Name = "start")] public string? Start { get; init; }
    /// <summary>The facility raced at; left out, the reference facility.</summary>
    [FromQuery(Name = "trackId")] public Guid? TrackId { get; init; }
    /// <summary>Lap length in metres (100-1000), for a track VeloTime does not have.</summary>
    [FromQuery(Name = "lapMetres")] public double? LapMetres { get; init; }
    /// <summary>A time in seconds (20-3600) to make the schedule for.</summary>
    [FromQuery(Name = "target")] public double? Target { get; init; }
    /// <summary>Entries to use whatever the rules say.</summary>
    [FromQuery(Name = "include")] public Guid[]? Include { get; init; }
    /// <summary>Entries to leave out.</summary>
    [FromQuery(Name = "exclude")] public Guid[]? Exclude { get; init; }

    internal string? Error() =>
        Start is not (null or RaceStarts.Standing or RaceStarts.Flying) ? "Use start Standing or Flying."
        : LapMetres is { } lap && !(lap is >= 100 and <= 1000) ? "Use a lapMetres of 100-1000."
        : Target is { } target && !(target is >= 20 and <= 3600) ? "Use a target of 20-3600 seconds."
        : Include?.Length > MaxEntries || Exclude?.Length > MaxEntries ? $"Use at most {MaxEntries} include and exclude entries."
        : null;
}

/// <summary>
/// Race pace: a rider's recent efforts moved to a race's air, with a range and a lap schedule (docs/race-pace-plan.md,
/// api/race-pace-contract.md). Worked out on every read; only the race effort marks are stored. The rider themself or a coach
/// with <c>rider.view</c>; not open to personal access tokens, and nothing says who a rider rode behind.
/// </summary>
internal static class RacePaceEndpoints
{
    internal static readonly TimeSpan RecentWindow = TimeSpan.FromDays(90);
    internal static readonly TimeSpan MarkedWindow = TimeSpan.FromDays(365);
    /// <summary>The window of a track's average air.</summary>
    internal static readonly TimeSpan AverageWindow = TimeSpan.FromDays(365);
    /// <summary>Efforts the prediction rests on.</summary>
    internal const int UsedEfforts = 3;
    /// <summary>Efforts checked for clear air and start type at most, besides included ones.</summary>
    internal const int MaxExamined = 20;
    /// <summary>The fastest recent results read; each effort can have several overlapping ones.</summary>
    internal const int MaxCandidates = 300;
    /// <summary>An effort with more than this share of its passings just behind somebody counts as drafting.</summary>
    internal const double MaxSheltered = 0.10;
    /// <summary>How far an effort's samples may add up from its distance before it counts as incomplete.</summary>
    private const double DistanceTolerance = 0.02;

    internal static void MapRacePaceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me/items/{statisticsItemId:guid}").RequireAuthorization().WithTags(["RiderSessions"]);
        me.MapGet("/race-pace", Get).WithName("GetOwnRacePace")
            .WithSummary("Get the time the signed-in rider can expect over a statistics item's distance in given air, with a realistic range and a lap schedule, from their own recent efforts")
            .ProducesRead();
        me.MapPut("/race-efforts/{entryId:guid}", Mark).WithName("MarkOwnRaceEffort")
            .WithSummary("Mark one of the signed-in rider's results as raced, so the race pace starts from it").ProducesMark();
        me.MapDelete("/race-efforts/{entryId:guid}", Unmark).WithName("UnmarkOwnRaceEffort")
            .WithSummary("Remove the race mark of one of the signed-in rider's results").ProducesMark();

        // Not on the /riders/{riderId} groups that accept mcp:read personal tokens.
        var rider = endpoints.MapGroup("/riders/{riderId:guid}/items/{statisticsItemId:guid}").RequireAuthorization().WithTags(["RiderSessions"]);
        rider.MapGet("/race-pace", RiderGet).WithName("GetRiderRacePace")
            .WithSummary("Get the time a rider can expect over a statistics item's distance in given air (the rider themself or their coach)")
            .ProducesRead();
        rider.MapPut("/race-efforts/{entryId:guid}", RiderMark).WithName("MarkRiderRaceEffort")
            .WithSummary("Mark one of a rider's results as raced (the rider themself or their coach)").ProducesMark();
        rider.MapDelete("/race-efforts/{entryId:guid}", RiderUnmark).WithName("UnmarkRiderRaceEffort")
            .WithSummary("Remove the race mark of one of a rider's results (the rider themself or their coach)").ProducesMark();
    }

    private static void ProducesRead(this RouteHandlerBuilder route) => route
        .Produces<RacePaceDTO>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status402PaymentRequired)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

    private static void ProducesMark(this RouteHandlerBuilder route) => route
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

    private static async Task<Results<Ok<RacePaceDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> Get(Guid statisticsItemId,
        ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, IFacilityCourseHistoryReader courses,
        TimeProvider clock, [AsParameters] RacePaceQuery query, [AsParameters] RiderConditionsReferenceQuery reference,
        CancellationToken cancellationToken) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await PaceOf(rider, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, courses, clock, query, reference, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RacePaceDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderGet(Guid riderId,
        Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        FacilityGate gate, IFacilityCourseHistoryReader courses, TimeProvider clock, [AsParameters] RacePaceQuery query,
        [AsParameters] RiderConditionsReferenceQuery reference, CancellationToken cancellationToken) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await PaceOf(riderId, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, courses, clock, query, reference, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> Mark(Guid statisticsItemId, Guid entryId, ClaimsPrincipal user,
        StatisticsDbContext storage, FacilityGate gate, TimeProvider clock, CancellationToken cancellationToken) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await SetMarkAsync(rider, rider, true, statisticsItemId, entryId, storage, gate, clock, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> Unmark(Guid statisticsItemId, Guid entryId, ClaimsPrincipal user,
        StatisticsDbContext storage, FacilityGate gate, TimeProvider clock, CancellationToken cancellationToken) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await SetMarkAsync(rider, rider, false, statisticsItemId, entryId, storage, gate, clock, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> RiderMark(Guid riderId, Guid statisticsItemId, Guid entryId,
        ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate, TimeProvider clock,
        CancellationToken cancellationToken) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken) && RiderSessionEndpoints.Rider(user) is { } caller
            ? await SetMarkAsync(riderId, caller, true, statisticsItemId, entryId, storage, gate, clock, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> RiderUnmark(Guid riderId, Guid statisticsItemId, Guid entryId,
        ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate, TimeProvider clock,
        CancellationToken cancellationToken) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken) && RiderSessionEndpoints.Rider(user) is { } caller
            ? await SetMarkAsync(riderId, caller, false, statisticsItemId, entryId, storage, gate, clock, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> SetMarkAsync(Guid rider, Guid caller, bool raced, Guid itemId,
        Guid entryId, StatisticsDbContext storage, FacilityGate gate, TimeProvider clock, CancellationToken cancellationToken)
    {
        var scope = await gate.ScopeAsync(cancellationToken);
        if (await Candidates(storage, rider, scope, itemId).SingleOrDefaultAsync(c => c.EntryId == entryId, cancellationToken) is not { } entry)
            return TypedResults.NotFound();

        // Replacing whatever overlaps keeps one mark per effort when a recompute has moved the entry a little.
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        await storage.Set<RaceEffortMark>().Where(m => m.UserId == rider && m.StatisticsItemId == itemId
                && m.TransponderId == entry.TransponderId && m.TimeStart < entry.TimeEnd && m.TimeEnd > entry.TimeStart)
            .ExecuteDeleteAsync(cancellationToken);
        if (raced)
        {
            storage.Add(new RaceEffortMark
            {
                UserId = rider, StatisticsItemId = itemId, TransponderId = entry.TransponderId, TimeStart = entry.TimeStart,
                TimeEnd = entry.TimeEnd, MarkedByUserId = caller, MarkedAtUtc = clock.GetUtcNow().UtcDateTime
            });
            await storage.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>A valid result of the rider for the item.</summary>
    private sealed class Candidate
    {
        public Guid EntryId { get; init; }
        public Guid SessionId { get; init; }
        public DateTime SessionStart { get; init; }
        public Guid FacilityId { get; init; }
        public Guid TransponderId { get; init; }
        public DateTime TimeStart { get; init; }
        public DateTime TimeEnd { get; init; }
        public TimeSpan Duration { get; init; }
        public bool Derny { get; init; }

        public bool Overlaps(DateTime start, DateTime end) => TimeStart < end && TimeEnd > start;
    }

    /// <summary>What an effort's samples and the passings around it say.</summary>
    /// <param name="Marks">Null when the samples do not add up to the effort.</param>
    private sealed record Look(IReadOnlyList<PaceMark>? Marks, bool Standing, bool Sheltered);

    private sealed record Chosen(Candidate Effort, double? Density, bool Race, Look? Look, string? Reason);

    private static IQueryable<Candidate> Candidates(StatisticsDbContext storage, Guid rider, FacilityScope scope, Guid itemId) =>
        storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(e => e.StatsProfileUserId == rider && e.IsValid && e.StatisticsItem.Id == itemId)
            .Join(RiderSessionEndpoints.Owned(storage, rider, scope).Where(s => s.SportType == SportType.TrackCycling),
                e => e.SessionId, s => s.Id, (e, s) => new Candidate
                {
                    EntryId = e.Id, SessionId = s.Id, SessionStart = s.TimeStart, FacilityId = s.FacilityId, TransponderId = e.TransponderId,
                    TimeStart = e.TimeStart, TimeEnd = e.TimeEnd, Duration = e.Duration, Derny = e.DernyPaced
                });

    private static async Task<Results<Ok<RacePaceDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> PaceOf(Guid rider, FacilityScope scope,
        Guid itemId, HttpContext http, StatisticsDbContext storage, IFacilityCourseHistoryReader courses, TimeProvider clock,
        RacePaceQuery query, RiderConditionsReferenceQuery referenceQuery, CancellationToken cancellationToken)
    {
        var (custom, referenceError) = referenceQuery.Validate();
        if ((query.Error() ?? referenceError) is { } error)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: error);
        if (referenceQuery.FacilityId is { } asked && !scope.Allows(asked) || query.TrackId is { } at && !scope.Allows(at))
            return FacilityInactive.Problem();
        http.Response.Headers.CacheControl = "no-store";
        if (await storage.Set<StatisticsItem>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken) is not { } item)
            return TypedResults.NotFound();
        if (item.DistanceMode != StatisticsDistanceMode.Fixed || item.Sport is not (null or SportType.TrackCycling)
            || item.Distance is < (float)RacePace.MinDistance or > (float)RacePace.MaxDistance)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Race pace needs a fixed distance of {RacePace.MinDistance:0}-{RacePace.MaxDistance:0} m in track cycling.");

        var now = clock.GetUtcNow().UtcDateTime;
        var (candidates, marks) = await CandidatesAsync(storage, rider, scope, itemId, query.Include ?? [], now, cancellationToken);

        // The track and its air.
        var trackId = query.TrackId ?? referenceQuery.FacilityId
            ?? (custom is null ? candidates.MaxBy(c => c.TimeEnd)?.FacilityId : null);
        var (reference, outdoor) = await AirAsync(storage, trackId, referenceQuery, custom, now, cancellationToken);
        var trackLap = query.LapMetres ?? (trackId is { } track ? await LapAsync(courses, track, now, cancellationToken) : null);

        var examiner = await Examiner.CreateAsync(storage, rider, candidates, item.Distance, cancellationToken);
        RacePaceDTO Answer(string? none, bool standing, IReadOnlyList<Chosen> chosen, double? lap = null) => new(itemId, item.Distance,
            standing ? RaceStarts.Standing : RaceStarts.Flying, lap ?? trackLap ?? RacePace.DefaultLapMetres, trackId, none,
            chosen.Count(c => c.Look is { Marks: not null } look && look.Standing != standing), reference, null, null, null, null, null, false, [],
            chosen.Select(c => Effort(c, reference?.AirDensity, item.Distance, standing)).ToList());

        if (outdoor) return TypedResults.Ok(Answer(NoRacePaceReasons.Outdoor, query.Start == RaceStarts.Standing, []));
        if (candidates.Count == 0) return TypedResults.Ok(Answer(NoRacePaceReasons.NoEfforts, query.Start == RaceStarts.Standing, []));
        if (reference?.AirDensity is not { } density)
            return TypedResults.Ok(Answer(NoRacePaceReasons.AirDensity, query.Start == RaceStarts.Standing, []));

        var standingStart = query.Start != RaceStarts.Flying;
        var picked = await ChooseAsync(candidates, marks, query, examiner, density, item.Distance, standingStart, cancellationToken);
        // An effort the caller added counts whatever its start, so it says nothing about which one to show.
        if (query.Start is null && !picked.Any(c => c.Reason is null && query.Include?.Contains(c.Effort.EntryId) != true))
        {
            var flying = await ChooseAsync(candidates, marks, query, examiner, density, item.Distance, false, cancellationToken);
            // With neither, the answer is about the flying start, the more common one.
            (standingStart, picked) = (false, flying);
        }
        var used = picked.Where(c => c.Reason is null).ToList();
        var ordered = used.Concat(picked.Where(c => c.Reason is not null)).ToList();
        if (used.Count == 0) return TypedResults.Ok(Answer(NoRacePaceReasons.NoEfforts, standingStart, ordered));

        double Moved(Chosen c) => RacePace.Move(c.Effort.Duration.TotalSeconds, c.Density!.Value, density, item.Distance, standingStart);
        var prediction = RacePace.Predict(used.Select(Moved).ToList());
        var lapMetres = trackLap ?? examiner.LapOf(used[0].Effort) ?? RacePace.DefaultLapMetres;
        var opening = standingStart
            ? RacePace.Opening(used.Where(c => c.Look is { Marks: not null, Standing: true }).Select(c => c.Look!.Marks!).ToList())
            : null;
        var whole = query.Target ?? prediction.Expected;
        var splits = new List<RacePaceSplitDTO>();
        var before = TimeSpan.Zero;
        foreach (var mark in RacePace.Schedule(item.Distance, lapMetres, whole, opening))
        {
            var time = Seconds(mark.Seconds);
            splits.Add(new RacePaceSplitDTO(mark.Metres, time, time - before));
            before = time;
        }
        return TypedResults.Ok(Answer(null, standingStart, ordered, lapMetres) with
        {
            Expected = Seconds(prediction.Expected), RangeFrom = Seconds(prediction.From), RangeTo = Seconds(prediction.To),
            AirEffectSeconds = prediction.Expected - used.Average(c => c.Effort.Duration.TotalSeconds),
            Target = query.Target is { } target ? Seconds(target) : null,
            TargetOutsideRange = query.Target is { } t && (t < prediction.From || t > prediction.To),
            Splits = splits
        });
    }

    /// <summary>The recent results, the marked and the included ones, and the marks.</summary>
    private static async Task<(List<Candidate> Candidates, List<RaceEffortMark> Marks)> CandidatesAsync(StatisticsDbContext storage, Guid rider,
        FacilityScope scope, Guid itemId, Guid[] include, DateTime now, CancellationToken cancellationToken)
    {
        var all = Candidates(storage, rider, scope, itemId);
        var recent = now - RecentWindow;
        var found = await all.Where(c => c.TimeEnd >= recent && c.TimeEnd <= now)
            .OrderBy(c => c.Duration).ThenBy(c => c.TimeEnd).ThenBy(c => c.EntryId).Take(MaxCandidates).ToListAsync(cancellationToken);
        var since = now - MarkedWindow;
        var marks = await storage.Set<RaceEffortMark>().AsNoTracking()
            .Where(m => m.UserId == rider && m.StatisticsItemId == itemId && m.TimeEnd >= since)
            .OrderByDescending(m => m.TimeEnd).Take(RacePaceQuery.MaxEntries).ToListAsync(cancellationToken);
        foreach (var mark in marks)
            found.AddRange(await all.Where(c => c.TransponderId == mark.TransponderId && c.TimeStart < mark.TimeEnd && c.TimeEnd > mark.TimeStart)
                .ToListAsync(cancellationToken));
        if (include.Length > 0) found.AddRange(await all.Where(c => include.Contains(c.EntryId)).ToListAsync(cancellationToken));
        return (found.DistinctBy(c => c.EntryId).ToList(), marks);
    }

    /// <summary>
    /// The efforts to use and those passed over on the way: included ones, then marked races, then the fastest in the race's
    /// air, one per session, until there are enough.
    /// </summary>
    private static async Task<List<Chosen>> ChooseAsync(IReadOnlyList<Candidate> candidates, IReadOnlyList<RaceEffortMark> marks,
        RacePaceQuery query, Examiner examiner, double density, double metres, bool standing, CancellationToken cancellationToken)
    {
        var include = (query.Include ?? []).ToHashSet();
        var exclude = (query.Exclude ?? []).ToHashSet();
        // The result of the marked effort: the one that lies closest to the mark, as others only overlap it.
        var raced = marks.Select(m => candidates.Where(c => c.TransponderId == m.TransponderId && c.Overlaps(m.TimeStart, m.TimeEnd))
                .MinBy(c => (c.TimeEnd - m.TimeEnd).Duration() + (c.TimeStart - m.TimeStart).Duration())?.EntryId)
            .OfType<Guid>().ToHashSet();
        var ordered = candidates.Select(c => (Effort: c, Density: examiner.DensityOf(c), Race: raced.Contains(c.EntryId)))
            .OrderBy(c => include.Contains(c.Effort.EntryId) ? 0 : c.Race ? 1 : 2)
            .ThenBy(c => c.Density is { } own
                ? RacePace.Move(c.Effort.Duration.TotalSeconds, own, density, metres, standing) : c.Effort.Duration.TotalSeconds)
            .ThenBy(c => c.Effort.TimeEnd).ThenBy(c => c.Effort.EntryId);

        var chosen = new List<Chosen>();
        var (used, examined) = (0, 0);
        foreach (var (effort, own, race) in ordered)
        {
            var included = include.Contains(effort.EntryId);
            if (!included && (used >= UsedEfforts || examined >= MaxExamined)) break;
            // Overlapping results are one effort, but with another start a neighbour may still be the right one.
            if (chosen.Any(c => c.Reason != RaceEffortReasons.OtherStart && effort.Overlaps(c.Effort.TimeStart, c.Effort.TimeEnd))) continue;
            if (!included && !race && chosen.Any(c => c.Reason is null && c.Effort.SessionId == effort.SessionId)) continue;
            examined += included ? 0 : 1;
            Look? look = null;
            string? reason = exclude.Contains(effort.EntryId) ? RaceEffortReasons.Excluded : own is null ? RaceEffortReasons.AirDensity : null;
            if (reason is null)
            {
                look = await examiner.LookAsync(effort, cancellationToken);
                if (!included)
                    reason = examiner.Outdoor(effort) ? RaceEffortReasons.Outdoor
                        : effort.Derny ? RaceEffortReasons.Derny
                        : look.Marks is null ? RaceEffortReasons.Incomplete
                        : look.Standing != standing ? RaceEffortReasons.OtherStart
                        : look.Sheltered && !race ? RaceEffortReasons.Drafting : null;
            }
            if (reason is null) used++;
            chosen.Add(new Chosen(effort, own, race, look, reason));
        }
        return chosen;
    }

    /// <summary>The race's air and whether its track is outdoors.</summary>
    private static async Task<(RiderConditionsReferenceDTO? Reference, bool Outdoor)> AirAsync(StatisticsDbContext storage, Guid? trackId,
        RiderConditionsReferenceQuery query, CustomReference? custom, DateTime now, CancellationToken cancellationToken)
    {
        var all = storage.Set<FacilityConditionsHour>().AsNoTracking().Where(h => h.HourStart <= now);
        var outdoor = trackId is { } track && await all.Where(h => h.FacilityId == track).OrderByDescending(h => h.HourStart)
            .Select(h => h.Environment).FirstOrDefaultAsync(cancellationToken) == "Outdoor";
        if (custom is not null)
            return (new RiderConditionsReferenceDTO("Custom", null, null, custom.AirDensity, null, false, custom.Elevation, custom.Pressure,
                custom.Temperature, custom.RelativeHumidity), outdoor);
        if ((query.FacilityId ?? trackId) is not { } facility) return (null, outdoor);

        var since = now - (query.IsCurrent ? RiderConditionsEndpoints.CurrentWindow : AverageWindow);
        var hours = all.Where(h => h.FacilityId == facility && h.HourStart >= since && h.AirDensity != null);
        if (query.IsCurrent)
            return (await hours.OrderByDescending(h => h.HourStart).FirstOrDefaultAsync(cancellationToken) is { } latest
                ? new RiderConditionsReferenceDTO("Facility", RiderConditionsReferenceQuery.Current, facility, latest.AirDensity,
                    RiderSessionEndpoints.Utc(latest.HourStart), false)
                : null, outdoor);
        var average = await hours.GroupBy(h => h.FacilityId).Select(g => new { Count = g.Count(), Mean = g.Average(h => h.AirDensity!.Value) })
            .SingleOrDefaultAsync(cancellationToken);
        return (average is { Count: >= RiderConditionsEndpoints.ReferenceMinimumHours }
            ? new RiderConditionsReferenceDTO("Facility", RiderConditionsReferenceQuery.Average, facility, average.Mean, null, false)
            : null, outdoor);
    }

    /// <summary>The lap of the facility's layout now; null when it has none or Facilities cannot answer.</summary>
    private static async Task<double?> LapAsync(IFacilityCourseHistoryReader courses, Guid facility, DateTime now, CancellationToken cancellationToken)
    {
        try
        {
            var history = await courses.GetFacilityCourseAsync(facility, cancellationToken);
            return FacilityLaps.LapLines(history).Select(line => history.ResolveDistance(line, line, now)?.ClosedLoopDistanceMetres)
                .FirstOrDefault(lap => lap is >= 100 and <= 1000);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return null; // The efforts' own lap stands in.
        }
    }

    private static RacePaceEffortDTO Effort(Chosen c, double? density, double metres, bool standing) => new(c.Effort.EntryId, c.Effort.SessionId,
        c.Effort.FacilityId, RiderSessionEndpoints.Utc(c.Effort.TimeEnd), c.Effort.Duration, c.Density,
        c.Density is { } own && density is { } race ? Seconds(RacePace.Move(c.Effort.Duration.TotalSeconds, own, race, metres, standing)) : null,
        c.Look is { Marks: not null } look ? look.Standing ? RaceStarts.Standing : RaceStarts.Flying : null, c.Race, c.Reason is null, c.Reason);

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));

    /// <summary>Reads what is needed to judge efforts, each at most once.</summary>
    private sealed class Examiner(StatisticsDbContext storage, double metres, Dictionary<(Guid, DateTime), FacilityConditionsHour> hours, List<Guid> own)
    {
        private readonly Dictionary<Guid, Look> looks = [];
        private readonly Dictionary<Guid, double> laps = [];

        public static async Task<Examiner> CreateAsync(StatisticsDbContext storage, Guid rider, IReadOnlyList<Candidate> candidates, double metres,
            CancellationToken cancellationToken)
        {
            var facilities = candidates.Select(c => c.FacilityId).Distinct().ToList();
            var starts = candidates.SelectMany(c => RiderConditionsEndpoints.SessionHours(c.SessionStart, c.TimeEnd)).Distinct().ToList();
            var hours = candidates.Count == 0 ? [] : (await storage.Set<FacilityConditionsHour>().AsNoTracking()
                    .Where(h => facilities.Contains(h.FacilityId) && starts.Contains(h.HourStart) && h.AirDensity != null).ToListAsync(cancellationToken))
                .ToDictionary(h => (h.FacilityId, h.HourStart));
            // The rider's other transponders are not somebody else.
            var own = candidates.Count == 0 ? [] : await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All)
                .Select(s => s.TransponderId).Distinct().ToListAsync(cancellationToken);
            return new Examiner(storage, metres, hours, own);
        }

        public double? DensityOf(Candidate effort) => HourOf(effort)?.AirDensity;

        public bool Outdoor(Candidate effort) => HourOf(effort)?.Environment == "Outdoor";

        public double? LapOf(Candidate effort) => laps.TryGetValue(effort.EntryId, out var lap) ? lap : null;

        private FacilityConditionsHour? HourOf(Candidate effort) => RiderConditionsEndpoints.SessionHours(effort.SessionStart, effort.TimeEnd)
            .Select(start => hours.GetValueOrDefault((effort.FacilityId, start))).FirstOrDefault(h => h is not null);

        public async Task<Look> LookAsync(Candidate effort, CancellationToken cancellationToken)
        {
            if (looks.TryGetValue(effort.EntryId, out var known)) return known;
            return looks[effort.EntryId] = await ReadAsync(effort, cancellationToken);
        }

        private async Task<Look> ReadAsync(Candidate effort, CancellationToken cancellationToken)
        {
            // The effort's samples and the one it came from.
            var samples = await storage.Set<Sample>().AsNoTracking()
                .Where(s => s.SessionId == effort.SessionId && s.TimeEnd >= effort.TimeStart && s.TimeEnd <= effort.TimeEnd)
                .OrderBy(s => s.TimeStart).ThenBy(s => s.Id)
                .Select(s => new { s.TimeStart, s.TimeEnd, s.Distance, s.Speed, s.StartPassingId, s.ClosedLoopDistanceMetres })
                .ToListAsync(cancellationToken);
            var inside = samples.Where(s => s.TimeStart >= effort.TimeStart).ToList();
            if (inside.Count == 0 || inside[0].TimeStart != effort.TimeStart || inside[^1].TimeEnd != effort.TimeEnd
                || Math.Abs(inside.Sum(s => s.Distance) / metres - 1) > DistanceTolerance)
                return new Look(null, false, false);

            var marks = new List<PaceMark> { new(0, 0) };
            foreach (var sample in inside)
                marks.Add(new PaceMark(marks[^1].Metres + sample.Distance, (sample.TimeEnd - effort.TimeStart).TotalSeconds));
            var lap = inside[0].ClosedLoopDistanceMetres is > 0 and var loop ? loop : RacePace.DefaultLapMetres;
            laps[effort.EntryId] = lap;
            var standing = RacePace.IsStanding(marks, lap, samples.LastOrDefault(s => s.TimeStart < effort.TimeStart)?.Speed);

            var ids = inside.Select(s => s.StartPassingId).ToList();
            var facts = storage.Set<PassingFact>().AsNoTracking();
            var loops = await facts.Where(p => ids.Contains(p.PassingId)).Select(p => new { p.TimingPointId, p.Time }).ToListAsync(cancellationToken);
            var points = loops.Select(p => p.TimingPointId).Distinct().ToList();
            var from = effort.TimeStart.AddSeconds(-SteadyEfforts.ShelterSeconds);
            var others = await facts.Where(p => p.Time >= from && p.Time <= effort.TimeEnd && points.Contains(p.TimingPointId) && !own.Contains(p.TransponderId))
                .Select(p => new { p.TimingPointId, p.Time, p.TransponderId }).ToListAsync(cancellationToken);
            var traffic = new TrackTraffic(others.Select(p => (p.TimingPointId, p.Time, p.TransponderId)));
            return new Look(marks, standing, loops.Count(p => traffic.JustAhead(p.TimingPointId, p.Time)) > MaxSheltered * loops.Count);
        }
    }
}

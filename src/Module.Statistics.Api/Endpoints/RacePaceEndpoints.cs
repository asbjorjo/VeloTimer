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
    /// <summary>Efforts the rules pick for the prediction, before any the caller adds.</summary>
    internal const int UsedEfforts = 3;
    /// <summary>Efforts listed as passed over at most, besides raced and left-out ones; all of them are considered.</summary>
    internal const int MaxPassedOver = 20;
    /// <summary>Recent results read at most, far more than 90 days of riding give with a result every lap.</summary>
    internal const int MaxCandidates = 10_000;
    /// <summary>Sessions whose samples are read in one query.</summary>
    private const int SessionBatch = 10;
    /// <summary>Sessions in the list races are marked from.</summary>
    internal const int MaxListed = 400;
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
        me.MapGet("/race-efforts", List).WithName("ListOwnRaceEfforts")
            .WithSummary("List the signed-in rider's best result of each session of the last year, to mark races in").ProducesList();
        me.MapPut("/race-efforts/{entryId:guid}", Mark).WithName("MarkOwnRaceEffort")
            .WithSummary("Mark one of the signed-in rider's results as raced, so the race pace starts from it").ProducesMark();
        me.MapDelete("/race-efforts/{entryId:guid}", Unmark).WithName("UnmarkOwnRaceEffort")
            .WithSummary("Remove the race mark of one of the signed-in rider's results").ProducesMark();

        // Not on the /riders/{riderId} groups that accept mcp:read personal tokens.
        var rider = endpoints.MapGroup("/riders/{riderId:guid}/items/{statisticsItemId:guid}").RequireAuthorization().WithTags(["RiderSessions"]);
        rider.MapGet("/race-pace", RiderGet).WithName("GetRiderRacePace")
            .WithSummary("Get the time a rider can expect over a statistics item's distance in given air (the rider themself or their coach)")
            .ProducesRead();
        rider.MapGet("/race-efforts", RiderList).WithName("ListRiderRaceEfforts")
            .WithSummary("List a rider's best result of each session of the last year, to mark races in (the rider themself or their coach)").ProducesList();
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

    private static void ProducesList(this RouteHandlerBuilder route) => route
        .Produces<RaceEffortsDTO>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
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

    private static async Task<Results<Ok<RaceEffortsDTO>, NotFound, ForbidHttpResult>> List(Guid statisticsItemId, ClaimsPrincipal user,
        HttpContext http, StatisticsDbContext storage, FacilityGate gate, TimeProvider clock, CancellationToken cancellationToken) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await ListAsync(rider, statisticsItemId, http, storage, gate, clock, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RaceEffortsDTO>, NotFound, ForbidHttpResult>> RiderList(Guid riderId, Guid statisticsItemId,
        ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate, TimeProvider clock,
        CancellationToken cancellationToken) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await ListAsync(riderId, statisticsItemId, http, storage, gate, clock, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RaceEffortsDTO>, NotFound, ForbidHttpResult>> ListAsync(Guid rider, Guid itemId, HttpContext http,
        StatisticsDbContext storage, FacilityGate gate, TimeProvider clock, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await storage.Set<StatisticsItem>().AnyAsync(i => i.Id == itemId, cancellationToken)) return TypedResults.NotFound();
        var now = clock.GetUtcNow().UtcDateTime;
        var all = Candidates(storage, rider, await gate.ScopeAsync(cancellationToken), itemId);
        var bests = await all.Where(c => c.TimeEnd >= now - MarkedWindow && c.TimeEnd <= now).GroupBy(c => c.SessionId)
            .Select(g => g.OrderBy(c => c.Duration).ThenBy(c => c.TimeEnd).ThenBy(c => c.EntryId).First()).ToListAsync(cancellationToken);
        var (near, marks) = await MarkedAsync(storage, all, rider, itemId, now, cancellationToken);
        var raced = RacedEntries(marks, near);
        var races = near.Where(c => raced.Contains(c.EntryId)).ToList();
        // A session with a marked race shows that one, whether or not it was the session's best.
        var sessions = races.Select(c => c.SessionId).ToHashSet();
        return TypedResults.Ok(new RaceEffortsDTO(races.Concat(bests.Where(c => !sessions.Contains(c.SessionId)))
            .OrderByDescending(c => c.TimeEnd).Take(MaxListed)
            .Select(c => new RaceEffortDTO(c.EntryId, c.SessionId, c.FacilityId, RiderSessionEndpoints.Utc(c.TimeEnd), c.Duration, raced.Contains(c.EntryId)))
            .ToList()));
    }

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
            try { await storage.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException)
            {
                // The same mark made at the same moment is as good as this one.
                await transaction.RollbackAsync(cancellationToken);
                if (!await storage.Set<RaceEffortMark>().AsNoTracking().AnyAsync(m => m.UserId == rider && m.StatisticsItemId == itemId
                        && m.TransponderId == entry.TransponderId && m.TimeStart == entry.TimeStart, cancellationToken)) throw;
                return TypedResults.NoContent();
            }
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

    /// <summary>What an effort's samples say.</summary>
    /// <param name="Marks">Null when the samples do not add up to the effort.</param>
    /// <param name="Passings">The passing each sample starts at.</param>
    private sealed record Look(IReadOnlyList<PaceMark>? Marks, bool Standing, double Lap, IReadOnlyList<Guid> Passings);

    /// <param name="Added">Used because the caller asked for it, not by the rules.</param>
    private sealed record Chosen(Candidate Effort, double? Density, bool Race, Look? Look, string? Reason, bool Added = false);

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

        var flying = await ChooseAsync(candidates, marks, query, examiner, density, item.Distance, false, null, now, cancellationToken);
        var standingStart = query.Start != RaceStarts.Flying;
        // Riding onto the track and winding up looks like a standing start, but is far off what the rider does flying.
        var best = flying.Where(c => c is { Reason: null, Added: false })
            .Select(c => (double?)RacePace.Move(c.Effort.Duration.TotalSeconds, c.Density!.Value, density, item.Distance, false)).Min();
        var picked = !standingStart ? flying : await ChooseAsync(candidates, marks, query, examiner, density, item.Distance, true,
            best * RacePace.StandingWithin + RacePace.ModelStartCost, now, cancellationToken);
        // An effort the caller added counts whatever its start, so it says nothing about which one to show.
        if (query.Start is null && !picked.Any(c => c is { Reason: null, Added: false }))
            (standingStart, picked) = (false, flying); // With neither, the answer is about the more common one.
        double Pace(Chosen c) => c.Density is { } own
            ? RacePace.Move(c.Effort.Duration.TotalSeconds, own, density, item.Distance, standingStart) : c.Effort.Duration.TotalSeconds;
        var used = picked.Where(c => c.Reason is null).OrderByDescending(c => c.Race).ThenBy(Pace).ToList();
        var ordered = used.Concat(picked.Where(c => c.Reason is not null).OrderBy(Pace)).ToList();
        if (used.Count == 0) return TypedResults.Ok(Answer(NoRacePaceReasons.NoEfforts, standingStart, ordered));

        var prediction = RacePace.Predict(used.Select(Pace).ToList());
        var lapMetres = trackLap
            // An effort at another track says nothing about the lap of this one.
            ?? used.FirstOrDefault(c => c.Look is { Marks: not null } && (trackId is null || c.Effort.FacilityId == trackId))?.Look!.Lap
            ?? RacePace.DefaultLapMetres;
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
        var (near, marks) = await MarkedAsync(storage, all, rider, itemId, now, cancellationToken);
        found.AddRange(near);
        if (include.Length > 0) found.AddRange(await all.Where(c => include.Contains(c.EntryId)).ToListAsync(cancellationToken));
        return (found.DistinctBy(c => c.EntryId).ToList(), marks);
    }

    /// <summary>The marks of the last year and the results that overlap them.</summary>
    private static async Task<(List<Candidate> Near, List<RaceEffortMark> Marks)> MarkedAsync(StatisticsDbContext storage, IQueryable<Candidate> all,
        Guid rider, Guid itemId, DateTime now, CancellationToken cancellationToken)
    {
        var since = now - MarkedWindow;
        var marks = storage.Set<RaceEffortMark>().AsNoTracking().Where(m => m.UserId == rider && m.StatisticsItemId == itemId && m.TimeEnd >= since);
        var known = await marks.ToListAsync(cancellationToken);
        return (known.Count == 0 ? [] : await all.Where(c => marks.Any(m => m.TransponderId == c.TransponderId
            && c.TimeStart < m.TimeEnd && c.TimeEnd > m.TimeStart)).ToListAsync(cancellationToken), known);
    }

    /// <summary>The result of each marked effort: the one that lies closest to the mark, as others only overlap it.</summary>
    private static HashSet<Guid> RacedEntries(IReadOnlyList<RaceEffortMark> marks, IReadOnlyList<Candidate> candidates) =>
        marks.Select(m => candidates.Where(c => c.TransponderId == m.TransponderId && c.Overlaps(m.TimeStart, m.TimeEnd))
                .MinBy(c => (c.TimeEnd - m.TimeEnd).Duration() + (c.TimeStart - m.TimeStart).Duration())?.EntryId)
            .OfType<Guid>().ToHashSet();

    /// <summary>
    /// The efforts to use, and those passed over on the way: marked races, then the fastest in the race's air, one per session,
    /// until there are enough. Efforts the caller includes come on top of those.
    /// </summary>
    /// <param name="slowest">The slowest time in the race's air the rules take, besides marked races; null for any.</param>
    private static async Task<List<Chosen>> ChooseAsync(IReadOnlyList<Candidate> candidates, IReadOnlyList<RaceEffortMark> marks,
        RacePaceQuery query, Examiner examiner, double density, double metres, bool standing, double? slowest, DateTime now, CancellationToken cancellationToken)
    {
        var include = (query.Include ?? []).Except(query.Exclude ?? []).ToHashSet();
        var exclude = (query.Exclude ?? []).ToHashSet();
        var raced = RacedEntries(marks, candidates);
        Chosen Judged(Candidate effort, string? reason, Look? look = null, bool added = false) =>
            new(effort, examiner.DensityOf(effort), raced.Contains(effort.EntryId), look, reason, added);

        // Leaving an effort out leaves out the results that overlap it, or the next lap's would take its place.
        var left = candidates.Where(c => exclude.Contains(c.EntryId)).ToList();
        var recent = now - RecentWindow;
        var ordered = candidates.Where(c => c.TimeEnd >= recent || raced.Contains(c.EntryId))
            .Where(c => !left.Any(l => c.Overlaps(l.TimeStart, l.TimeEnd)))
            .OrderBy(c => raced.Contains(c.EntryId) ? 0 : 1)
            .ThenBy(c => examiner.DensityOf(c) is { } own
                ? RacePace.Move(c.Duration.TotalSeconds, own, density, metres, standing) : c.Duration.TotalSeconds)
            .ThenBy(c => c.TimeEnd).ThenBy(c => c.EntryId).ToList();

        var used = new List<Chosen>();
        var passed = new List<Chosen>();
        for (var i = 0; i < ordered.Count && used.Count < UsedEfforts; i++)
        {
            var effort = ordered[i];
            var race = raced.Contains(effort.EntryId);
            if (used.Any(c => effort.Overlaps(c.Effort.TimeStart, c.Effort.TimeEnd) || !race && c.Effort.SessionId == effort.SessionId)) continue;
            var reason = examiner.DensityOf(effort) is null ? RaceEffortReasons.AirDensity
                : examiner.Outdoor(effort) ? RaceEffortReasons.Outdoor
                : effort.Derny ? RaceEffortReasons.Derny : null;
            Look? look = null;
            if (reason is null)
            {
                look = await examiner.LookAsync(effort, ordered.Skip(i), cancellationToken);
                reason = look.Marks is null ? RaceEffortReasons.Incomplete
                    : look.Standing != standing ? RaceEffortReasons.OtherStart
                    : !race && slowest is { } limit && RacePace.Move(effort.Duration.TotalSeconds, examiner.DensityOf(effort)!.Value, density,
                        metres, standing) > limit ? RaceEffortReasons.Slow
                    : !race && await examiner.ShelteredAsync(effort, look, cancellationToken) ? RaceEffortReasons.Drafting : null;
            }
            (reason is null ? used : passed).Add(Judged(effort, reason, look));
        }

        foreach (var effort in candidates.Where(c => include.Contains(c.EntryId)).OrderBy(c => c.TimeEnd).ThenBy(c => c.EntryId))
        {
            if (used.Any(c => c.Effort.EntryId == effort.EntryId || c.Added && effort.Overlaps(c.Effort.TimeStart, c.Effort.TimeEnd))) continue;
            passed.RemoveAll(c => c.Effort.EntryId == effort.EntryId);
            if (examiner.DensityOf(effort) is null)
            {
                passed.Insert(0, Judged(effort, RaceEffortReasons.AirDensity));
                continue;
            }
            // Another result of the same effort gives way to the one asked for.
            used.RemoveAll(c => effort.Overlaps(c.Effort.TimeStart, c.Effort.TimeEnd));
            used.Add(Judged(effort, null, await examiner.LookAsync(effort, [effort], cancellationToken), added: true));
        }

        // One line per session is enough to say why it was passed over, and none for what overlaps an effort in use.
        var shown = passed.Where(c => !used.Any(u => c.Effort.Overlaps(u.Effort.TimeStart, u.Effort.TimeEnd))).ToList();
        bool Kept(Chosen c) => c.Race || include.Contains(c.Effort.EntryId);
        return [.. used, .. left.Select(c => Judged(c, RaceEffortReasons.Excluded)), .. shown.Where(Kept),
            .. shown.Where(c => !Kept(c)).DistinctBy(c => c.Effort.SessionId).Take(MaxPassedOver)];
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
        private readonly Dictionary<Guid, List<SampleRow>> samples = [];
        private readonly Dictionary<Guid, HashSet<Guid>> sheltered = [];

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

        private FacilityConditionsHour? HourOf(Candidate effort) => RiderConditionsEndpoints.SessionHours(effort.SessionStart, effort.TimeEnd)
            .Select(start => hours.GetValueOrDefault((effort.FacilityId, start))).FirstOrDefault(h => h is not null);

        /// <param name="next">What may be asked for after this, to read the samples of several sessions at once.</param>
        public async Task<Look> LookAsync(Candidate effort, IEnumerable<Candidate> next, CancellationToken cancellationToken)
        {
            if (looks.TryGetValue(effort.EntryId, out var known)) return known;
            if (!samples.ContainsKey(effort.SessionId))
            {
                var sessions = next.Select(c => c.SessionId).Prepend(effort.SessionId).Where(id => !samples.ContainsKey(id)).Distinct()
                    .Take(SessionBatch).ToList();
                foreach (var session in sessions) samples[session] = [];
                foreach (var row in await storage.Set<Sample>().AsNoTracking().Where(s => sessions.Contains(s.SessionId))
                    .OrderBy(s => s.TimeStart).ThenBy(s => s.Id)
                    .Select(s => new SampleRow(s.SessionId, s.TimeStart, s.TimeEnd, s.Distance, s.Speed, s.StartPassingId, s.ClosedLoopDistanceMetres))
                    .ToListAsync(cancellationToken))
                    samples[row.SessionId].Add(row);
            }
            return looks[effort.EntryId] = Read(effort, samples[effort.SessionId]);
        }

        private Look Read(Candidate effort, List<SampleRow> session)
        {
            var inside = session.Where(s => s.TimeStart >= effort.TimeStart && s.TimeEnd <= effort.TimeEnd).ToList();
            if (inside.Count == 0 || inside[0].TimeStart != effort.TimeStart || inside[^1].TimeEnd != effort.TimeEnd
                || Math.Abs(inside.Sum(s => s.Distance) / metres - 1) > DistanceTolerance)
                return new Look(null, false, 0, []);

            var marks = new List<PaceMark> { new(0, 0) };
            foreach (var sample in inside)
                marks.Add(new PaceMark(marks[^1].Metres + sample.Distance, (sample.TimeEnd - effort.TimeStart).TotalSeconds));
            var lap = inside[0].Lap is > 0 and var loop ? loop : RacePace.DefaultLapMetres;
            // The sample the effort came from, when it follows on.
            var before = session.LastOrDefault(s => s.TimeStart < effort.TimeStart && s.TimeEnd == effort.TimeStart);
            return new Look(marks, RacePace.IsStanding(marks, lap, before?.Speed), lap, inside.Select(s => s.StartPassingId).ToList());
        }

        /// <summary>Whether too many of the effort's passings came just behind somebody else (as <see cref="TrackTraffic.JustAhead"/>).</summary>
        public async Task<bool> ShelteredAsync(Candidate effort, Look look, CancellationToken cancellationToken)
        {
            if (!sheltered.TryGetValue(effort.SessionId, out var behind))
            {
                var session = samples[effort.SessionId];
                var (from, to) = (session[0].TimeStart, session[^1].TimeEnd);
                var earliest = from.AddSeconds(-SteadyEfforts.ShelterSeconds);
                var facts = storage.Set<PassingFact>().AsNoTracking();
                var others = facts.Where(o => o.Time >= earliest && o.Time <= to && !own.Contains(o.TransponderId));
                sheltered[effort.SessionId] = behind = (await facts
                    .Where(p => p.TransponderId == effort.TransponderId && p.Time >= from && p.Time <= to)
                    // The latest one before each passing: a plain Any becomes a hash join over everybody on track.
                    .Where(p => others.Where(o => o.TimingPointId == p.TimingPointId && o.Time < p.Time
                        && o.Time >= p.Time.AddSeconds(-SteadyEfforts.ShelterSeconds)).Max(o => (DateTime?)o.Time) != null)
                    .Select(p => p.PassingId).ToListAsync(cancellationToken)).ToHashSet();
            }
            return look.Passings.Count(behind.Contains) > MaxSheltered * look.Passings.Count;
        }

        private sealed record SampleRow(Guid SessionId, DateTime TimeStart, DateTime TimeEnd, double Distance, double Speed, Guid StartPassingId, double? Lap);
    }
}

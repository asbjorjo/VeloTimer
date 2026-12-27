using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Riders' scores for a period, for the Challenges service (docs/challenges-plan.md "New read in Statistics"). They
/// answer with rider ids and private riders, so only its service account may read them. The counting is that of lap totals
/// (<see cref="LapDistance"/>) and leaderboards (<see cref="RiderBest"/>), so a challenge and an info screen agree.
/// </summary>
internal static class ChallengeScoreEndpoints
{
    internal const int MaxFacilities = 200;
    internal const int MaxRiders = 10_000;
    internal const int MaxDays = 370;

    /// <summary>
    /// A request's range covers new or changed passings; the worker widens it to the whole session when it runs. No
    /// session is longer than this.
    /// </summary>
    private static readonly TimeSpan SessionReach = TimeSpan.FromDays(1);

    internal static void MapChallengeScoreEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/challenge-scores").RequireAuthorization(AccessPolicies.ScoresRead).WithTags(["ChallengeScores"]);
        group.MapPost("", Scores).WithName("GetChallengeScores")
            .WithSummary("Score riders on a metric for results that end in a UTC period at the given facilities (Challenges service account only)")
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapGet("/items/{itemId:guid}", Item).WithName("GetChallengeItem")
            .WithSummary("Get the name of a statistics item a challenge can be ranked by (Challenges service account only)");
        group.MapPost("/rider-names", Names).WithName("GetChallengeRiderNames")
            .WithSummary("Get the current names of riders with statistics (Challenges service account only)");
    }

    private static async Task<Results<Ok<ChallengeScoresDTO>, ValidationProblem, ProblemHttpResult, ForbidHttpResult>> Scores(
        ChallengeScoresRequest request, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, OfficialStartGate official,
        FacilityLaps laps, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (!AdministrationAuthorization.IsServiceAccount(user)) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        var errors = Validate(request);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var facilities = FacilityScope.Of(request.FacilityIds);
        // Before the scores: whatever was queued by now and is gone has been applied to them.
        var pending = await PendingAsync(storage, request, cancellationToken);
        OfficialStarts starts;
        try
        {
            // A challenge's result is kept for good, so it never counts without the opening dates.
            starts = await official.StartsAsync(storage, cancellationToken, required: true);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger(loggers).LogWarning(exception, "Challenge scores could not read the facilities' opening dates.");
            return TypedResults.Problem("Facility opening dates could not be read; try again shortly.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        var riders = Riders(storage, request.RiderIds);
        if (request.Metric == ChallengeScoreMetric.BestTime)
            return TypedResults.Ok(await BestTimesAsync(storage, request, facilities, starts, riders, pending, cancellationToken));

        StatisticsItem? lap;
        try
        {
            lap = await LapDistance.LapItemAsync(laps, null, facilities, cancellationToken);
        }
        catch (FacilityLapsUnavailableException exception)
        {
            Logger(loggers).LogWarning(exception, "Challenge scores could not resolve the facility laps.");
            return LapDistance.LapsUnavailable();
        }
        if (lap is null) return TypedResults.Ok(new ChallengeScoresDTO(null, pending, []));

        var entries = Entries(storage, lap.Key, riders).Visible(facilities);
        var window = EntryHourWindow.For(storage, request.From, request.To);
        var totals = window is not null
            ? await LapDistance.WindowPerProfileAsync(storage, window, entries, lap, null, facilities, starts, cancellationToken, riders)
            : await LapDistance.PerProfileAsync(starts.Official(Inside(entries, request)), cancellationToken);
        if (totals.Any(row => row.Uncountable != 0))
            return TypedResults.Problem("Lap distance snapshots require correction before challenge scores can be loaded.",
                statusCode: StatusCodes.Status409Conflict);
        var days = request.Metric == ChallengeScoreMetric.ActiveDays
            ? await ActiveDaysAsync(storage, request, window, entries, lap, facilities, starts, riders, cancellationToken)
            : [];

        var counted = totals.Where(row => row.Count > 0).ToList();
        var isPublic = await PublicAsync(storage, counted.Select(row => row.UserId), cancellationToken);
        return TypedResults.Ok(new ChallengeScoresDTO(lap.Name, pending, counted.Select(row => new ChallengeRiderScoreDTO(row.UserId,
            request.Metric switch
            {
                ChallengeScoreMetric.Distance => row.Distance,
                ChallengeScoreMetric.ActiveDays => days.GetValueOrDefault(row.UserId),
                _ => row.Count
            }, row.Count, row.Distance, null, isPublic(row.UserId))).ToList()));
    }

    private static ILogger Logger(ILoggerFactory loggers) => loggers.CreateLogger("VeloTime.Module.Statistics.Api.ChallengeScores");

    private static async Task<ChallengeScoresDTO> BestTimesAsync(StatisticsDbContext storage, ChallengeScoresRequest request,
        FacilityScope facilities, OfficialStarts starts, IQueryable<StatsProfile> riders, bool pending, CancellationToken cancellationToken)
    {
        var itemId = request.StatisticsItemId!.Value;
        var name = await storage.Set<StatisticsItem>().AsNoTracking().Where(item => item.Id == itemId).Select(item => item.Name)
            .SingleOrDefaultAsync(cancellationToken);
        if (name is null) return new ChallengeScoresDTO(null, pending, []);
        var bests = await RiderBest.PerRiderAsync(storage, itemId, null, facilities, starts, int.MaxValue, cancellationToken,
            request.From.UtcDateTime, request.To.UtcDateTime, excludeDernyPaced: request.ExcludeDernyPaced, riders: riders);
        var isPublic = await PublicAsync(storage, bests.Select(best => best.UserId), cancellationToken);
        return new ChallengeScoresDTO(name, pending, bests.Select(best => new ChallengeRiderScoreDTO(best.UserId, best.Duration.TotalSeconds,
            null, null, new DateTimeOffset(DateTime.SpecifyKind(best.TimeEnd, DateTimeKind.Utc)), isPublic(best.UserId))).ToList());
    }

    /// <summary>
    /// Distinct local days with a lap per rider. Whole UTC hours come from the rollup, unless the zone's days do not start
    /// on a whole UTC hour (India, for one): then an hour can hold two days, and the laps are read instead.
    /// </summary>
    private static async Task<Dictionary<Guid, int>> ActiveDaysAsync(StatisticsDbContext storage, ChallengeScoresRequest request,
        EntryHourWindow? window, IQueryable<StatisticsEntry> entries, StatisticsItem lap, FacilityScope facilities, OfficialStarts starts,
        IQueryable<StatsProfile> riders, CancellationToken cancellationToken)
    {
        var zone = request.TimeZone;
        var useRollup = window is not null && StartsDaysOnWholeHours(TimeZoneInfo.FindSystemTimeZoneById(zone), request.From, request.To);
        var days = starts.Official(useRollup ? window!.Edges(entries) : Inside(entries, request))
            .Select(entry => new { UserId = entry.StatsProfileUserId!.Value, Day = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(entry.TimeEnd, zone).Date });
        if (useRollup)
            days = days.Union(starts.Official(window!.Hours(storage, lap.Id, null, riders).InFacilities(storage, null, facilities, hour => hour.FacilityKey))
                .Select(hour => new { UserId = hour.StatsProfileUserId, Day = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(hour.HourStart, zone).Date }));
        return await days.Distinct().GroupBy(day => day.UserId).Select(group => new { UserId = group.Key, Days = group.Count() })
            .ToDictionaryAsync(row => row.UserId, row => row.Days, cancellationToken);
    }

    internal static bool StartsDaysOnWholeHours(TimeZoneInfo zone, DateTimeOffset from, DateTimeOffset to)
    {
        for (var at = from; at < to.AddDays(1); at = at.AddDays(1))
            if (zone.GetUtcOffset(at) is var offset && offset.Ticks % TimeSpan.TicksPerHour != 0) return false;
        return true;
    }

    /// <summary>
    /// Whether a queued recompute can still change a result in the period. A transponder's request does not say where its
    /// passings were, so it counts for every facility.
    /// </summary>
    private static Task<bool> PendingAsync(StatisticsDbContext storage, ChallengeScoresRequest request, CancellationToken cancellationToken)
    {
        var (from, to) = (request.From.UtcDateTime - SessionReach, request.To.UtcDateTime + SessionReach);
        var facilities = request.FacilityIds;
        return storage.Set<RecomputeRequest>().AsNoTracking().AnyAsync(queued =>
            (queued.FromUtc == null || queued.FromUtc < to) && (queued.ToUtc == null || queued.ToUtc >= from) &&
            (queued.FacilityId == null || facilities.Contains(queued.FacilityId.Value)), cancellationToken);
    }

    private static IQueryable<StatsProfile> Riders(StatisticsDbContext storage, IReadOnlyList<Guid>? ids) => ids is null
        ? storage.Set<StatsProfile>().AsNoTracking().Where(profile => profile.IsPublic)
        : storage.Set<StatsProfile>().AsNoTracking().Where(profile => ids.Contains(profile.UserId));

    private static IQueryable<StatisticsEntry> Entries(StatisticsDbContext storage, int itemKey, IQueryable<StatsProfile> riders) =>
        storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => entry.IsValid && entry.StatisticsItemKey == itemKey &&
            riders.Any(profile => profile.UserId == entry.StatsProfileUserId));

    private static IQueryable<StatisticsEntry> Inside(IQueryable<StatisticsEntry> entries, ChallengeScoresRequest request)
    {
        var (from, to) = (request.From.UtcDateTime, request.To.UtcDateTime);
        return entries.Where(entry => entry.TimeEnd >= from && entry.TimeEnd < to);
    }

    /// <summary>Who of the scored riders is public, read after the scores: someone who just went private is not listed.</summary>
    private static async Task<Func<Guid, bool>> PublicAsync(StatisticsDbContext storage,
        IEnumerable<Guid> scored, CancellationToken cancellationToken)
    {
        var ids = scored.ToArray();
        var found = (await storage.Set<StatsProfile>().AsNoTracking().Where(profile => profile.IsPublic && ids.Contains(profile.UserId))
            .Select(profile => profile.UserId).ToListAsync(cancellationToken)).ToHashSet();
        return found.Contains;
    }

    private static async Task<Results<Ok<ChallengeItemDTO>, NotFound, ForbidHttpResult>> Item(
        Guid itemId, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        if (!AdministrationAuthorization.IsServiceAccount(user)) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        return await storage.Set<StatisticsItem>().AsNoTracking().Where(item => item.Id == itemId)
            .Select(item => new ChallengeItemDTO(item.Id, item.Name)).SingleOrDefaultAsync(cancellationToken) is { } found
            ? TypedResults.Ok(found) : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<IReadOnlyList<ChallengeRiderNameDTO>>, ValidationProblem, ForbidHttpResult>> Names(
        ChallengeRiderNamesRequest request, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        if (!AdministrationAuthorization.IsServiceAccount(user)) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        if (request.RiderIds is null || request.RiderIds.Count > MaxRiders)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["riderIds"] = [$"Give at most {MaxRiders} riders."] });
        var ids = request.RiderIds;
        return TypedResults.Ok<IReadOnlyList<ChallengeRiderNameDTO>>(await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => ids.Contains(profile.UserId))
            .Select(profile => new ChallengeRiderNameDTO(profile.UserId, profile.ProfileName, profile.IsPublic)).ToListAsync(cancellationToken));
    }

    private static Dictionary<string, string[]> Validate(ChallengeScoresRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Enum.IsDefined(request.Metric)) errors["metric"] = ["Select a known metric."];
        if (request.Metric == ChallengeScoreMetric.BestTime != request.StatisticsItemId is not null)
            errors["statisticsItemId"] = ["Give a statistics item for a best time, and only then."];
        if (request.FacilityIds is not { Count: > 0 and <= MaxFacilities }) errors["facilityIds"] = [$"Give 1 to {MaxFacilities} facilities."];
        if (request.To <= request.From || request.To - request.From > TimeSpan.FromDays(MaxDays))
            errors["to"] = [$"End after the start, at most {MaxDays} days later."];
        if (!FacilityTimeZone.IsValid(request.TimeZone)) errors["timeZone"] = ["Give an IANA time zone."];
        if (request.RiderIds is { Count: > MaxRiders }) errors["riderIds"] = [$"Give at most {MaxRiders} riders."];
        return errors;
    }
}

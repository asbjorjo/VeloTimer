using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A rider's all-time personal bests per statistics item, their lap count, and their best results for one item. The
/// <c>/me</c> routes read the token's rider; the <c>/riders/{riderId}</c> routes serve the rider themself or a coach with
/// <c>rider.view</c> on them (as the session routes do). Private profiles still see their own results. Only facilities
/// in the caller's scope count.
/// <para>
/// Every read is bounded by the rider's (item, facility) pairs, which come from the trigger-kept
/// <see cref="StatisticsEntryTotal"/> rows on PostgreSQL (from the entries on SQLite, which has no triggers): bests are
/// one correlated LIMIT 1 probe per pair and top lists one LIMIT probe per facility, both walking
/// <c>ix_statistics_entry_rider_best</c> (item, rider, facility, duration, time_end, id) in duration order.
/// </para>
/// </summary>
internal static class RiderPersonalBestEndpoints
{
    internal const int DefaultTopLimit = 10;
    internal const int MaxTopLimit = 50;

    /// <summary>
    /// Results read per facility before overlapping ones are dropped. Sliding-window items keep a window per lap, so
    /// one long effort yields several overlapping results; this leaves room for ten distinct efforts.
    /// </summary>
    internal const int CandidatesPerFacility = 300;

    internal static void MapRiderPersonalBestEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization().WithTags(["RiderSessions"]);
        me.MapGet("/personal-bests", Get).WithName("GetOwnPersonalBests")
            .WithSummary("Get the signed-in rider's all-time best valid result per statistics item and their lap count")
            .Produces<RiderPersonalBestsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapGet("/items/{statisticsItemId:guid}/personal-bests", Top).WithName("GetOwnItemTopResults")
            .WithSummary($"Get the signed-in rider's best valid results for a statistics item that do not overlap in time, best first (default {DefaultTopLimit}, at most {MaxTopLimit})")
            .Produces<RiderItemTopResultsDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        // The MCP server reads riders, the caller included, through these routes with mcp:read personal tokens
        // (docs/mcp-server-plan.md); every route here is a GET.
        var rider = endpoints.MapGroup("/riders/{riderId:guid}").RequireAuthorization()
            .AllowPersonalToken(PersonalTokenScopes.McpRead).WithTags(["RiderSessions"]);
        rider.MapGet("/personal-bests", RiderGet).WithName("GetRiderPersonalBests")
            .WithSummary("Get a rider's all-time best valid result per statistics item and their lap count (the rider themself or their coach)")
            .Produces<RiderPersonalBestsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        rider.MapGet("/items/{statisticsItemId:guid}/personal-bests", RiderTop).WithName("GetRiderItemTopResults")
            .WithSummary($"Get a rider's best valid results for a statistics item that do not overlap in time, best first (the rider themself or their coach)")
            .Produces<RiderItemTopResultsDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<Results<Ok<RiderPersonalBestsDTO>, ForbidHttpResult>> Get(ClaimsPrincipal user, HttpContext http,
        StatisticsDbContext storage, FacilityGate gate, FacilityLaps laps, ILogger<FacilityLaps> logger,
        CancellationToken cancellationToken) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? TypedResults.Ok(await BestsOf(rider, await gate.ScopeAsync(cancellationToken), http, storage, laps, logger, cancellationToken))
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderPersonalBestsDTO>, ForbidHttpResult>> RiderGet(Guid riderId, ClaimsPrincipal user,
        HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate, FacilityLaps laps,
        ILogger<FacilityLaps> logger, CancellationToken cancellationToken) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? TypedResults.Ok(await BestsOf(riderId, await gate.ScopeAsync(cancellationToken), http, storage, laps, logger, cancellationToken))
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderItemTopResultsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> Top(
        Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken, int limit = DefaultTopLimit) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await TopOf(rider, await gate.ScopeAsync(cancellationToken), statisticsItemId, limit, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderItemTopResultsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderTop(
        Guid riderId, Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access,
        StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken, int limit = DefaultTopLimit) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await TopOf(riderId, await gate.ScopeAsync(cancellationToken), statisticsItemId, limit, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private sealed record Pair(int ItemKey, short FacilityKey, long Count);

    private sealed class PairKey
    {
        public int ItemKey { get; init; }
        public short FacilityKey { get; init; }
    }

    /// <summary>The rider's (item, facility) pairs with valid results in scope, as a query to correlate probes with.</summary>
    private static IQueryable<PairKey> PairKeys(StatisticsDbContext storage, Guid rider, FacilityScope scope) =>
        storage.Database.IsNpgsql()
            ? storage.Set<StatisticsEntryTotal>().AsNoTracking()
                .Where(total => total.StatsProfileUserId == rider && total.EntryCount > 0)
                .InFacilities(storage, null, scope, total => total.FacilityKey)
                .Select(total => new PairKey { ItemKey = total.StatisticsItemKey, FacilityKey = total.FacilityKey })
            : storage.Set<StatisticsEntry>().AsNoTracking()
                .Where(entry => entry.StatsProfileUserId == rider && entry.IsValid).Visible(scope)
                .Select(entry => new PairKey { ItemKey = entry.StatisticsItemKey, FacilityKey = entry.FacilityKey })
                .Distinct();

    /// <summary>The rider's (item, facility) pairs with valid results, with their valid counts.</summary>
    private static async Task<List<Pair>> PairsAsync(StatisticsDbContext storage, Guid rider, FacilityScope scope,
        int? itemKey, CancellationToken cancellationToken)
    {
        if (storage.Database.IsNpgsql())
        {
            var totals = storage.Set<StatisticsEntryTotal>().AsNoTracking()
                .Where(total => total.StatsProfileUserId == rider && total.EntryCount > 0);
            if (itemKey is { } key) totals = totals.Where(total => total.StatisticsItemKey == key);
            return await totals.InFacilities(storage, null, scope, total => total.FacilityKey)
                .Select(total => new Pair(total.StatisticsItemKey, total.FacilityKey, total.EntryCount))
                .ToListAsync(cancellationToken);
        }
        var entries = storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(entry => entry.StatsProfileUserId == rider && entry.IsValid).Visible(scope);
        if (itemKey is { } item) entries = entries.Where(entry => entry.StatisticsItemKey == item);
        return (await entries.GroupBy(entry => new { entry.StatisticsItemKey, entry.FacilityKey })
                .Select(group => new { group.Key.StatisticsItemKey, group.Key.FacilityKey, Count = group.LongCount() })
                .ToListAsync(cancellationToken))
            .Select(row => new Pair(row.StatisticsItemKey, row.FacilityKey, row.Count)).ToList();
    }

    private static async Task<RiderPersonalBestsDTO> BestsOf(Guid rider, FacilityScope scope, HttpContext http,
        StatisticsDbContext storage, FacilityLaps laps, ILogger logger, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var pairs = await PairsAsync(storage, rider, scope, null, cancellationToken);
        var (lapCount, lapDistance) = await LapsAsync(storage, laps, logger, rider, scope, pairs, cancellationToken);
        if (pairs.Count == 0) return new RiderPersonalBestsDTO([], lapCount, lapDistance);

        // One correlated LIMIT 1 probe per (item, facility) pair, in one query; the pairs are few (items × facilities ridden).
        var entries = storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => entry.StatsProfileUserId == rider && entry.IsValid);
        var bestIds = PairKeys(storage, rider, scope).Select(pair => entries
            .Where(entry => entry.StatisticsItemKey == pair.ItemKey && entry.FacilityKey == pair.FacilityKey)
            .OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
            .Select(entry => (Guid?)entry.Id)
            .FirstOrDefault());
        var candidates = await Results(storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => bestIds.Contains(entry.Id)))
            .ToListAsync(cancellationToken);
        var counts = pairs.GroupBy(pair => pair.ItemKey).ToDictionary(group => group.Key, group => group.Sum(pair => pair.Count));
        var bests = candidates.GroupBy(row => row.ItemKey)
            .Select(group =>
            {
                var first = group.First();
                var bySpeed = RanksBySpeed(first.DistanceMode);
                var best = Ranked(group.Select(row => row.Result), bySpeed).First();
                return new RiderPersonalBestDTO(first.ItemId, first.Name, first.ItemDistance, bySpeed,
                    counts.GetValueOrDefault(group.Key), best);
            })
            .OrderBy(best => best.RankBySpeed ? 0 : 1).ThenBy(best => best.ItemDistanceMetres)
            .ThenBy(best => best.Name, StringComparer.Ordinal).ThenBy(best => best.StatisticsItemId)
            .ToList();
        var intermediates = await IntermediateTimes.ForEntriesAsync(storage, bests.Select(best => best.Best.EntryId).ToArray(), cancellationToken);
        bests = bests.Select(best => intermediates.TryGetValue(best.Best.EntryId, out var times)
            ? best with { Best = best.Best with { Intermediates = times } } : best).ToList();
        return new RiderPersonalBestsDTO(bests, lapCount, lapDistance);
    }

    private static async Task<Results<Ok<RiderItemTopResultsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> TopOf(
        Guid rider, FacilityScope scope, Guid statisticsItemId, int limit, HttpContext http, StatisticsDbContext storage,
        CancellationToken cancellationToken)
    {
        if (statisticsItemId == Guid.Empty || limit is < 1 or > MaxTopLimit)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Use a nonempty statistics item ID and a limit of 1-{MaxTopLimit}.");
        http.Response.Headers.CacheControl = "no-store";
        if (await storage.Set<StatisticsItem>().AsNoTracking().Where(item => item.Id == statisticsItemId)
                .Select(item => new { item.Key, item.DistanceMode }).SingleOrDefaultAsync(cancellationToken) is not { } item)
            return TypedResults.NotFound();

        var bySpeed = RanksBySpeed(item.DistanceMode);
        var candidates = new List<RiderPersonalResultDTO>();
        // One probe per facility in index order (few facilities per rider), merged in memory.
        foreach (var pair in await PairsAsync(storage, rider, scope, item.Key, cancellationToken))
        {
            var ids = storage.Set<StatisticsEntry>().AsNoTracking()
                .Where(entry => entry.StatisticsItemKey == pair.ItemKey && entry.StatsProfileUserId == rider &&
                    entry.FacilityKey == pair.FacilityKey && entry.IsValid)
                .OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                .Take(CandidatesPerFacility).Select(entry => entry.Id);
            candidates.AddRange((await Results(storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => ids.Contains(entry.Id)))
                .ToListAsync(cancellationToken)).Select(row => row.Result));
        }
        var top = Distinct(Ranked(candidates, bySpeed), limit);
        var intermediates = await IntermediateTimes.ForEntriesAsync(storage, top.Select(result => result.EntryId).ToArray(), cancellationToken);
        return TypedResults.Ok(new RiderItemTopResultsDTO(statisticsItemId, bySpeed, top.Select(result =>
            intermediates.TryGetValue(result.EntryId, out var times) ? result with { Intermediates = times } : result).ToList()));
    }

    /// <summary>Best first: shortest time for fixed distances, fastest for course-layout items whose length varies.</summary>
    internal static IEnumerable<RiderPersonalResultDTO> Ranked(IEnumerable<RiderPersonalResultDTO> results, bool bySpeed) =>
        (bySpeed
            ? results.OrderByDescending(result => result.Speed).ThenBy(result => result.Duration)
            : results.OrderBy(result => result.Duration).ThenByDescending(result => result.Speed))
        .ThenBy(result => result.TimeEnd).ThenBy(result => result.EntryId);

    /// <summary>
    /// The first <paramref name="limit"/> ranked results that do not overlap an earlier pick in time. Results touching
    /// at an instant (consecutive laps) do not overlap.
    /// </summary>
    internal static List<RiderPersonalResultDTO> Distinct(IEnumerable<RiderPersonalResultDTO> ranked, int limit)
    {
        var picked = new List<RiderPersonalResultDTO>();
        foreach (var result in ranked)
        {
            var start = result.TimeEnd - result.Duration;
            if (picked.Any(other => start < other.TimeEnd && other.TimeEnd - other.Duration < result.TimeEnd)) continue;
            picked.Add(result);
            if (picked.Count == limit) break;
        }
        return picked;
    }

    private static bool RanksBySpeed(StatisticsDistanceMode mode) => mode == StatisticsDistanceMode.CourseLayout;

    private sealed record ResultRow(int ItemKey, Guid ItemId, string Name, double ItemDistance, StatisticsDistanceMode DistanceMode,
        RiderPersonalResultDTO Result);

    private static IQueryable<ResultRow> Results(IQueryable<StatisticsEntry> entries) =>
        entries.Select(entry => new ResultRow(entry.StatisticsItemKey, entry.StatisticsItem.Id,
            entry.StatisticsItem.Name, entry.StatisticsItem.Distance, entry.StatisticsItem.DistanceMode,
            new RiderPersonalResultDTO(entry.Id, entry.SessionId, entry.Facility.Id,
                new DateTimeOffset(DateTime.SpecifyKind(entry.TimeEnd, DateTimeKind.Utc)), entry.Duration, entry.Speed, entry.DistanceMetres, entry.DernyPaced,
                entry.LeaderboardExclusion.Shown())));

    /// <summary>
    /// The rider's valid laps at the facilities they rode, each facility's lap from its layout, and their distance (the
    /// Hall of Fame lap rules: recorded distance snapshots only), or nulls when there is no lap item or it cannot be resolved now.
    /// </summary>
    private static async Task<(long? Count, double? Distance)> LapsAsync(StatisticsDbContext storage, FacilityLaps laps,
        ILogger logger, Guid rider, FacilityScope scope, List<Pair> pairs, CancellationToken cancellationToken)
    {
        if (pairs.Count == 0) return (0, 0);
        var facilityKeys = pairs.Select(pair => pair.FacilityKey).Distinct().ToArray();
        var facilityIds = await storage.Set<StatisticsFacility>().AsNoTracking()
            .Where(facility => facilityKeys.Contains(facility.Key)).Select(facility => facility.Id).ToListAsync(cancellationToken);
        StatisticsItem? lap;
        try
        {
            lap = await laps.ResolveAsync(facilityIds, cancellationToken);
        }
        catch (FacilityLapsUnavailableException exception)
        {
            logger.LogWarning(exception, "Personal bests could not resolve the facility laps; the lap count is left out.");
            return (null, null);
        }
        if (lap is not { } item) return (null, null);
        if (pairs.All(pair => pair.ItemKey != item.Key)) return (0, 0);
        if (storage.Database.IsNpgsql())
        {
            var totals = await storage.Set<StatisticsEntryTotal>().AsNoTracking()
                .Where(total => total.StatsProfileUserId == rider && total.StatisticsItemKey == item.Key && total.EntryCount > 0)
                .InFacilities(storage, null, scope, total => total.FacilityKey)
                .GroupBy(total => total.StatsProfileUserId)
                .Select(group => new
                {
                    Positive = group.Sum(total => total.PositiveDistanceCount),
                    Sum = group.Sum(total => total.PositiveDistanceSum)
                })
                .SingleOrDefaultAsync(cancellationToken);
            return totals is null ? (0, 0) : (totals.Positive, (double)totals.Sum);
        }
        var entries = storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(entry => entry.StatsProfileUserId == rider && entry.IsValid && entry.StatisticsItemKey == item.Key).Visible(scope);
        var row = (await LapDistance.PerProfileAsync(entries, cancellationToken)).SingleOrDefault();
        return row is null ? (0, 0) : (row.Count, row.Distance);
    }
}

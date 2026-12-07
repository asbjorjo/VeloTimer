using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

internal static class HallOfFameEndpoints
{
    internal static void MapHallOfFameEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/hall-of-fame", Get)
            .AllowAnonymous()
            .WithName("GetHallOfFame")
            .WithSummary("Get ten all-time public personal bests or lap totals; quantities use SI units")
            .ProducesProblem(400).ProducesProblem(402).ProducesProblem(409).ProducesProblem(503);

    private static async Task<Results<Ok<HallOfFameDTO>, ValidationProblem, ProblemHttpResult>> Get(
        HttpContext http, StatisticsDbContext storage, HybridCache cache, IConfiguration configuration,
        ILoggerFactory loggerFactory, FacilityGate gate, FacilityLaps laps, CancellationToken cancellationToken,
        string? category = null, string? facilityId = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        var duplicates = http.Request.Query.Where(pair => pair.Value.Count != 1)
            .ToDictionary(pair => pair.Key, _ => new[] { "Supply each parameter exactly once." });
        if (duplicates.Count != 0) return TypedResults.ValidationProblem(duplicates);
        var values = http.Request.Query.ToDictionary(pair => pair.Key, pair => (string?)pair.Value[0]);
        if (!HallOfFameQuery.TryParse(values, out var request, out var errors))
            return TypedResults.ValidationProblem(errors);

        // A hidden facility answers 402; the all-facility board covers only the visible facilities, and its cache key
        // carries the visibility, so a cached board never outlives a subscription change.
        var visible = await gate.ScopeAsync(cancellationToken);
        if (request.FacilityId is { } single && !visible.Allows(single)) return FacilityInactive.Problem();
        var (facilities, scope) = request.FacilityId is { } facility
            ? (FacilityScope.All, facility.ToString("N"))
            : (visible, $"all:{visible.Fingerprint}");
        var logger = loggerFactory.CreateLogger("HallOfFame");
        HallOfFameSnapshot snapshot;
        try
        {
            snapshot = await PublicLeaderboardCache.GetOrComputeAsync(cache, configuration,
                $"hall-of-fame:{request.Category}:{scope}",
                token => ComputeAsync(storage, laps, request, facilities, logger, token), cancellationToken);
        }
        catch (FacilityLapsUnavailableException exception)
        {
            logger.LogWarning(exception, "Hall of Fame could not resolve the facility laps.");
            return LapDistance.LapsUnavailable();
        }

        if (snapshot.Problem is { } problem)
            return TypedResults.Problem(problem, statusCode: 409);
        return TypedResults.Ok(new HallOfFameDTO(snapshot.IsAvailable,
            snapshot.Times.Select(row => new HallOfFameTimeDTO(row.ProfileName, row.Duration, row.SpeedMetresPerSecond, row.FacilityId)).ToList(),
            snapshot.Laps.Select(row => new HallOfFameLapsDTO(row.ProfileName, row.LapCount, row.TotalDistanceMetres)).ToList()));
    }

    private static async Task<HallOfFameSnapshot> ComputeAsync(StatisticsDbContext storage, FacilityLaps laps,
        HallOfFameRequest request, FacilityScope facilities, ILogger logger, CancellationToken cancellationToken)
    {
        // The lap categories take each facility's lap from its layout; the others rank the item carrying the slug.
        StatisticsItem item;
        if (HallOfFameQuery.IsLapCategory(request.Category))
        {
            if (await LapDistance.LapItemAsync(laps, request.FacilityId, facilities, cancellationToken) is not { } lap)
                return new HallOfFameSnapshot { IsAvailable = false };
            item = lap;
        }
        else if (await storage.Set<StatisticsItem>().AsNoTracking()
                     .SingleOrDefaultAsync(candidate => candidate.HallOfFameCategory == request.Category, cancellationToken) is { } ranked)
            item = ranked;
        else return new HallOfFameSnapshot { IsAvailable = false };

        var itemId = item.Id;
        var entries = storage.Set<StatisticsEntry>().AsNoTracking().Where(entry =>
            entry.StatisticsItem.Id == itemId && entry.IsValid &&
            entry.StatsProfile != null && entry.StatsProfile.IsPublic);
        if (request.FacilityId.HasValue)
            entries = entries.Where(entry => entry.Facility.Id == request.FacilityId.Value);
        entries = entries.Visible(facilities);

        if (request.Category == HallOfFameQuery.LapsCategory)
            return await ComputeLapsAsync(storage, entries, item, request.FacilityId, facilities, logger, cancellationToken);

        // Correlated LIMIT 1 probes, never a window over every entry of the item (what GroupBy(...).First() or
        // SelectMany(...Take(1)) over the entries translate to), which reads and sorts the item's whole history on every
        // request. Time categories probe each (rider, facility) on ix_statistics_entry_rider_best (RiderBest); the
        // all-facility lap category ranks by speed, because lap lengths differ between facilities, and probes each
        // rider on ix_statistics_entry_hall_of_fame_speed.
        List<HallOfFameTimeRow> times;
        if (request.Category == HallOfFameQuery.LapCategory && !request.FacilityId.HasValue)
        {
            var probe = await SpeedProbeAsync(storage, item.Key, facilities, cancellationToken);
            if (probe is null) return new HallOfFameSnapshot { IsAvailable = true, Times = [] };
            times = await storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => probe.Contains(entry.Id))
                .OrderByDescending(entry => entry.Speed).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                .Take(HallOfFameQuery.Limit)
                .Select(entry => new HallOfFameTimeRow
                {
                    ProfileName = entry.StatsProfile!.ProfileName,
                    Duration = entry.Duration,
                    SpeedMetresPerSecond = entry.Speed,
                    FacilityId = entry.Facility.Id
                })
                .ToListAsync(cancellationToken);
        }
        else
        {
            times = (await RiderBest.PerRiderAsync(storage, itemId, request.FacilityId, facilities, HallOfFameQuery.Limit,
                    cancellationToken, excludeDernyPaced: true))
                .Select(best => new HallOfFameTimeRow
                {
                    ProfileName = best.ProfileName, Duration = best.Duration, SpeedMetresPerSecond = best.Speed,
                    FacilityId = best.FacilityId
                })
                .ToList();
        }
        return new HallOfFameSnapshot { IsAvailable = true, Times = times };
    }

    /// <summary>
    /// Each public rider's fastest valid, unpaced entry of the item at the visible facilities, as entry ids. The probe
    /// compares only columns of <c>ix_statistics_entry_hall_of_fame_speed</c> (item key, rider, speed DESC, time_end,
    /// id) and the entry's facility key, with the item and facility keys resolved beforehand: a join inside the probe
    /// (item by UUID, profile visibility, facility by UUID) loses the index order, and PostgreSQL then reads and sorts
    /// each rider's whole history instead of stopping at the first row (seconds rather than milliseconds on millions
    /// of laps). Returns null when no facility is visible.
    /// </summary>
    private static async Task<IQueryable<Guid?>?> SpeedProbeAsync(StatisticsDbContext storage, int itemKey,
        FacilityScope facilities, CancellationToken cancellationToken)
    {
        // Hall of Fame times never include derny-paced entries (lap totals still count them).
        var entries = storage.Set<StatisticsEntry>().AsNoTracking().Where(entry =>
            entry.StatisticsItemKey == itemKey && entry.IsValid && !entry.DernyPaced &&
            entry.Speed > 0 && entry.Speed <= double.MaxValue);
        if (facilities.Visible is { } visible)
        {
            var ids = visible.ToList();
            var keys = await storage.Set<StatisticsFacility>().AsNoTracking()
                .Where(facility => ids.Contains(facility.Id)).Select(facility => facility.Key)
                .ToListAsync(cancellationToken);
            if (keys.Count == 0) return null;
            // A residual filter on the probe: it walks past a rider's laps at hidden facilities.
            entries = entries.Where(entry => keys.Contains(entry.FacilityKey));
        }

        return storage.Set<StatsProfile>().Where(profile => profile.IsPublic)
            .Select(profile => entries.Where(entry => entry.StatsProfileUserId == profile.UserId)
                .OrderByDescending(entry => entry.Speed).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                .Select(entry => (Guid?)entry.Id)
                .FirstOrDefault());
    }

    /// <summary>
    /// Per-profile all-time totals from the trigger-kept running totals (<see cref="LapDistance.AllTimePerProfileAsync"/>),
    /// not a pass over every lap; ranking and the top-ten cut happen in memory over one row per public profile.
    /// </summary>
    private static async Task<HallOfFameSnapshot> ComputeLapsAsync(StatisticsDbContext storage,
        IQueryable<StatisticsEntry> entries, StatisticsItem item, Guid? facilityId, FacilityScope facilities,
        ILogger logger, CancellationToken cancellationToken)
    {
        var totals = await LapDistance.AllTimePerProfileAsync(storage, entries, item, facilityId, facilities, cancellationToken);
        if (totals.Any(row => row.Uncountable != 0))
        {
            logger.LogWarning("Lap entries have missing or invalid distance snapshots.");
            return new HallOfFameSnapshot { Problem = "Lap distance snapshots require correction before this leaderboard can be loaded." };
        }

        var top = totals.Where(row => row.Count > 0)
            .OrderByDescending(row => row.Count).ThenBy(row => row.UserId)
            .Take(HallOfFameQuery.Limit).ToList();
        var names = await LapDistance.NamesAsync(storage, top.Select(row => row.UserId).ToList(), cancellationToken);
        return new HallOfFameSnapshot
        {
            IsAvailable = true,
            Laps = top.Where(row => names.ContainsKey(row.UserId)).Select(row => new HallOfFameLapsRow
            {
                ProfileName = names[row.UserId],
                LapCount = row.Count,
                TotalDistanceMetres = row.Distance
            }).ToList()
        };
    }

    // Cached through HybridCache (System.Text.Json with reference preservation), so these are plain
    // classes with settable properties rather than positional records.
    internal sealed class HallOfFameSnapshot
    {
        public bool IsAvailable { get; set; }
        public string? Problem { get; set; }
        public List<HallOfFameTimeRow> Times { get; set; } = [];
        public List<HallOfFameLapsRow> Laps { get; set; } = [];
    }

    internal sealed class HallOfFameTimeRow
    {
        public string ProfileName { get; set; } = "";
        public TimeSpan Duration { get; set; }
        public double SpeedMetresPerSecond { get; set; }
        public Guid FacilityId { get; set; }
    }

    internal sealed class HallOfFameLapsRow
    {
        public string ProfileName { get; set; } = "";
        public long LapCount { get; set; }
        public double TotalDistanceMetres { get; set; }
    }
}

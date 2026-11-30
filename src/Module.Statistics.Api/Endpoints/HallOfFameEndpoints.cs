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
    /// <summary>
    /// Seconds a computed leaderboard is reused. All-time leaderboards change slowly, and the lap
    /// totals aggregate reads every valid lap, so a short reuse window keeps the page fast. New results
    /// appear when it expires; definition edits and profile name or visibility changes evict it at once
    /// (<see cref="StatisticsCacheTags.ConfigurationDefinitions"/>, <see cref="StatisticsCacheTags.PublicLeaderboards"/>).
    /// 0 disables it.
    /// </summary>
    internal const string CacheSecondsSetting = "Statistics:HallOfFameCacheSeconds";
    private const int DefaultCacheSeconds = 300;

    internal static void MapHallOfFameEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/hall-of-fame", Get)
            .AllowAnonymous()
            .WithName("GetHallOfFame")
            .WithSummary("Get ten all-time public personal bests or lap totals; quantities use SI units")
            .ProducesProblem(400).ProducesProblem(409);

    private static async Task<Results<Ok<HallOfFameDTO>, ValidationProblem, ProblemHttpResult>> Get(
        HttpContext http, StatisticsDbContext storage, HybridCache cache, IConfiguration configuration,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken,
        string? category = null, string? facilityId = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        var duplicates = http.Request.Query.Where(pair => pair.Value.Count != 1)
            .ToDictionary(pair => pair.Key, _ => new[] { "Supply each parameter exactly once." });
        if (duplicates.Count != 0) return TypedResults.ValidationProblem(duplicates);
        var values = http.Request.Query.ToDictionary(pair => pair.Key, pair => (string?)pair.Value[0]);
        if (!HallOfFameQuery.TryParse(values, out var request, out var errors))
            return TypedResults.ValidationProblem(errors);

        var logger = loggerFactory.CreateLogger("HallOfFame");
        var seconds = configuration.GetValue(CacheSecondsSetting, DefaultCacheSeconds);
        var snapshot = seconds <= 0
            ? await ComputeAsync(storage, request, logger, cancellationToken)
            : await cache.GetOrCreateAsync(
                $"velotime:statistics:hall-of-fame:v1:{request.Category}:{request.FacilityId?.ToString("N") ?? "all"}",
                token => new ValueTask<HallOfFameSnapshot>(ComputeAsync(storage, request, logger, token)),
                new HybridCacheEntryOptions
                {
                    Expiration = TimeSpan.FromSeconds(seconds),
                    LocalCacheExpiration = TimeSpan.FromSeconds(Math.Min(seconds, 60))
                },
                [StatisticsCacheTags.ConfigurationDefinitions, StatisticsCacheTags.PublicLeaderboards],
                cancellationToken);

        if (snapshot.Problem is { } problem)
            return TypedResults.Problem(problem, statusCode: 409);
        return TypedResults.Ok(new HallOfFameDTO(snapshot.IsAvailable,
            snapshot.Times.Select(row => new HallOfFameTimeDTO(row.ProfileName, row.Duration, row.SpeedMetresPerSecond, row.FacilityId)).ToList(),
            snapshot.Laps.Select(row => new HallOfFameLapsDTO(row.ProfileName, row.LapCount, row.TotalDistanceMetres)).ToList()));
    }

    private static async Task<HallOfFameSnapshot> ComputeAsync(StatisticsDbContext storage, HallOfFameRequest request,
        ILogger logger, CancellationToken cancellationToken)
    {
        var name = HallOfFameQuery.ItemName(request.Category);
        var items = await LapDistance.FindByNameAsync(storage, name, cancellationToken);
        if (items.Count == 0) return new HallOfFameSnapshot { IsAvailable = false };
        if (items.Count != 1 || request.Category == "laps" && !LapDistance.HasCountableDefinition(items[0]))
        {
            logger.LogWarning(
                "Hall of Fame category {Category} has ambiguous definitions or an invalid lap distance.", request.Category);
            return new HallOfFameSnapshot { Problem = "The statistics definition must be corrected before this leaderboard can be loaded." };
        }

        var item = items[0];
        var itemId = item.Id;
        var entries = storage.Set<StatisticsEntry>().AsNoTracking().Where(entry =>
            entry.StatisticsItemId == itemId && entry.IsValid &&
            entry.StatsProfile != null && entry.StatsProfile.IsPublic);
        if (request.FacilityId.HasValue)
            entries = entries.Where(entry => entry.FacilityId == request.FacilityId.Value);

        if (request.Category == "laps")
            return await ComputeLapsAsync(storage, entries, item, logger, cancellationToken);

        // Each public profile's best entry id comes from a correlated LIMIT 1 subquery, which
        // PostgreSQL answers with one short index probe per profile on the per-profile indexes
        // (ix_statistics_entry_hall_of_fame_duration / _speed). A window over every entry of the
        // item (what GroupBy(...).First() or SelectMany(...Take(1)) translate to) reads and sorts
        // the item's whole history on every request. The facility filter already sits in
        // `entries`, so a profile's best is its best at that facility.
        var bySpeed = request.Category == "lap" && !request.FacilityId.HasValue;
        var profiles = storage.Set<StatsProfile>().Where(profile => profile.IsPublic);
        IQueryable<Guid?> bestIds;
        if (bySpeed)
        {
            var speedEntries = entries.Where(entry => entry.Speed > 0 && entry.Speed <= double.MaxValue);
            bestIds = profiles.Select(profile => speedEntries.Where(entry => entry.StatsProfileUserId == profile.UserId)
                .OrderByDescending(entry => entry.Speed).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                .Select(entry => (Guid?)entry.Id)
                .FirstOrDefault());
        }
        else
        {
            bestIds = profiles.Select(profile => entries.Where(entry => entry.StatsProfileUserId == profile.UserId)
                .OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                .Select(entry => (Guid?)entry.Id)
                .FirstOrDefault());
        }

        var winners = storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => bestIds.Contains(entry.Id));
        winners = bySpeed
            ? winners.OrderByDescending(entry => entry.Speed).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
            : winners.OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id);
        var times = await winners.Take(HallOfFameQuery.Limit)
            .Select(entry => new HallOfFameTimeRow
            {
                ProfileName = entry.StatsProfile!.ProfileName,
                Duration = entry.Duration,
                SpeedMetresPerSecond = entry.Speed,
                FacilityId = entry.FacilityId
            })
            .ToListAsync(cancellationToken);
        return new HallOfFameSnapshot { IsAvailable = true, Times = times };
    }

    /// <summary>
    /// One pass over the item's valid public laps, grouped by profile key alone so PostgreSQL streams
    /// the per-profile index without sorting every lap by name. The same pass counts entries with an
    /// uncountable distance, so the snapshot check costs no second scan. One row per public profile
    /// comes back; ranking and the top-ten cut happen in memory.
    /// </summary>
    private static async Task<HallOfFameSnapshot> ComputeLapsAsync(StatisticsDbContext storage,
        IQueryable<StatisticsEntry> entries, StatisticsItem item, ILogger logger, CancellationToken cancellationToken)
    {
        var fixedMode = item.DistanceMode == StatisticsDistanceMode.Fixed;
        var distance = LapDistance.Fallback(item);
        var totals = await entries.GroupBy(entry => entry.StatsProfileUserId)
            .Select(group => new
            {
                UserId = group.Key,
                Count = group.LongCount(entry => entry.DistanceMetres == null && fixedMode ||
                    entry.DistanceMetres > 0 && entry.DistanceMetres <= double.MaxValue),
                Distance = group.Sum(entry => entry.DistanceMetres == null
                    ? (fixedMode ? distance : 0)
                    : entry.DistanceMetres > 0 && entry.DistanceMetres <= double.MaxValue ? entry.DistanceMetres.Value : 0),
                Uncountable = group.LongCount(entry => entry.DistanceMetres == null && !fixedMode ||
                    entry.DistanceMetres != null && (entry.DistanceMetres <= 0 || entry.DistanceMetres > double.MaxValue))
            })
            .ToListAsync(cancellationToken);

        if (totals.Any(row => row.Uncountable != 0))
        {
            logger.LogWarning("Lap entries have missing or invalid distance snapshots.");
            return new HallOfFameSnapshot { Problem = "Lap distance snapshots require correction before this leaderboard can be loaded." };
        }

        var top = totals.Where(row => row.Count > 0 && row.UserId.HasValue)
            .OrderByDescending(row => row.Count).ThenBy(row => row.UserId!.Value)
            .Take(HallOfFameQuery.Limit).ToList();
        var ids = top.Select(row => row.UserId!.Value).ToList();
        var names = await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => ids.Contains(profile.UserId))
            .ToDictionaryAsync(profile => profile.UserId, profile => profile.ProfileName, cancellationToken);
        return new HallOfFameSnapshot
        {
            IsAvailable = true,
            Laps = top.Where(row => names.ContainsKey(row.UserId!.Value)).Select(row => new HallOfFameLapsRow
            {
                ProfileName = names[row.UserId!.Value],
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

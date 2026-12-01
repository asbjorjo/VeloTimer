using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Anonymous facility-scoped reads for info screens. Only valid entries of currently linked public
/// profiles count. Quantities are SI (seconds, metres, metres per second) and times are UTC.
/// See api/statistics-public-contract.md.
/// </summary>
internal static class PublicFacilityStatisticsEndpoints
{
    internal static void MapPublicFacilityStatisticsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/public/facilities/{facilityId}").AllowAnonymous();
        group.MapGet("/latest", GetLatest).WithName("GetPublicFacilityLatestEntries")
            .WithSummary("Get the newest valid public entries for an item at a facility; speed in m/s, distance in metres")
            .ProducesProblem(400).ProducesProblem(402);
        group.MapGet("/leaderboard", GetLeaderboard).WithName("GetPublicFacilityLeaderboard")
            .WithSummary("Get each public rider's best entry for an item at a facility in a UTC window, with competition ranks")
            .ProducesProblem(400).ProducesProblem(402);
        group.MapGet("/lap-totals", GetLapTotals).WithName("GetPublicFacilityLapTotals")
            .WithSummary("Get valid default-lap counts and summed distance in metres per public rider at a facility in a UTC window")
            .ProducesProblem(400).ProducesProblem(402).ProducesProblem(409);

        endpoints.MapGet("/public/lap-totals", GetAllFacilityLapTotals).AllowAnonymous().WithName("GetPublicLapTotals")
            .WithSummary("Get valid default-lap counts and summed distance in metres per public rider across all facilities in a UTC window")
            .ProducesProblem(400).ProducesProblem(409);
    }

    // Explicit string parameters document the wire contract in OpenAPI/NSwag; parsing uses the raw
    // single-valued query so malformed or duplicate values produce a 400 ValidationProblem.
    private static async Task<Results<Ok<PublicLatestEntriesDTO>, ValidationProblem, ProblemHttpResult>> GetLatest(
        HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken,
        string facilityId, string? itemId = null, string? limit = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Duplicates(http) is { } duplicates) return duplicates;
        if (!PublicFacilityStatisticsQuery.TryParseLatest(facilityId, Query(http), out var request, out var errors))
            return TypedResults.ValidationProblem(errors);
        if (!await gate.AllowsAsync(request!.FacilityId, cancellationToken)) return FacilityInactive.Problem();

        var rows = await PublicEntries(storage, request!.FacilityId)
            .Where(entry => entry.StatisticsItemId == request.StatisticsItemId)
            .OrderByDescending(entry => entry.TimeEnd).ThenByDescending(entry => entry.Id)
            .Take(request.Limit)
            .Select(entry => new
            {
                entry.Id, entry.StatsProfile!.ProfileName, entry.Duration, entry.Speed, entry.DistanceMetres, entry.TimeEnd,
                IsMulti = entry.StatisticsItemConfig is MultiStatisticsItemConfig
            })
            .ToListAsync(cancellationToken);
        var splits = await MultiSplits(storage, rows.Where(row => row.IsMulti).Select(row => row.Id).ToArray(), cancellationToken);
        return TypedResults.Ok(new PublicLatestEntriesDTO(rows.Select(row => new PublicLatestEntryDTO(
            row.Id, row.ProfileName, row.Duration, FiniteSpeed(row.Speed), row.DistanceMetres, Utc(row.TimeEnd),
            splits.GetValueOrDefault(row.Id, []))).ToList()));
    }

    private static async Task<Results<Ok<PublicLeaderboardDTO>, ValidationProblem, ProblemHttpResult>> GetLeaderboard(
        HttpContext http, StatisticsDbContext storage, HybridCache cache, IConfiguration configuration, FacilityGate gate,
        CancellationToken cancellationToken,
        string facilityId, string? itemId = null, string? from = null, string? to = null, string? limit = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Duplicates(http) is { } duplicates) return duplicates;
        if (!PublicFacilityStatisticsQuery.TryParseLeaderboard(facilityId, Query(http), out var request, out var errors))
            return TypedResults.ValidationProblem(errors);
        if (!await gate.AllowsAsync(request!.FacilityId, cancellationToken)) return FacilityInactive.Problem();

        // All-time boards change slowly and are polled by every screen showing them; windowed boards
        // (today, this season) stay live.
        var rows = request!.From is null && request.To is null
            ? await PublicLeaderboardCache.GetOrComputeAsync(cache, configuration,
                $"facility-leaderboard:{request.FacilityId:N}:{request.StatisticsItemId:N}:{request.Limit}",
                token => LeaderboardAsync(storage, request, token), cancellationToken)
            : await LeaderboardAsync(storage, request, cancellationToken);
        return TypedResults.Ok(new PublicLeaderboardDTO(rows.Select(row => new PublicLeaderboardRowDTO(
            row.Rank, row.EntryId, row.ProfileName, row.Duration, FiniteSpeed(row.Speed), Utc(row.TimeEnd))).ToList()));
    }

    private static async Task<List<LeaderboardRow>> LeaderboardAsync(StatisticsDbContext storage,
        PublicLeaderboardRequest request, CancellationToken cancellationToken)
    {
        var itemEntries = PublicEntries(storage, request.FacilityId)
            .Where(entry => entry.StatisticsItemId == request.StatisticsItemId);
        if (request.From is { } windowStart && EntryHourWindow.For(storage, windowStart, request.To) is { } window)
            return await HourlyLeaderboardAsync(storage, request, itemEntries, window, cancellationToken);

        var entries = Window(itemEntries, request.From, request.To);
        IQueryable<StatisticsEntry> winners;
        if (request.From is null)
        {
            // Open start (all time): one correlated LIMIT 1 probe per public profile on
            // ix_statistics_entry_hall_of_fame_duration, as in Hall of Fame, instead of a window over the
            // item's whole history.
            var bestIds = storage.Set<StatsProfile>().Where(profile => profile.IsPublic)
                .Select(profile => entries.Where(entry => entry.StatsProfileUserId == profile.UserId)
                    .OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                    .Select(entry => (Guid?)entry.Id)
                    .FirstOrDefault());
            winners = storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => bestIds.Contains(entry.Id));
        }
        else
        {
            // A window shorter than a whole hour (or SQLite, without the hourly rollup) reads only the window
            // (time_end range): the correlated per-profile Take(1) translates to ROW_NUMBER() OVER (PARTITION BY
            // profile ...) over the window's entries.
            winners = storage.Set<StatsProfile>().AsNoTracking()
                .Where(profile => profile.IsPublic)
                .SelectMany(profile => entries.Where(entry => entry.StatsProfileUserId == profile.UserId)
                        .OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                        .Take(1),
                    (profile, entry) => entry);
        }

        var rows = await winners.OrderBy(entry => entry.Duration)
            .ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
            .Take(request.Limit)
            .Select(entry => new LeaderboardRow
            {
                EntryId = entry.Id, ProfileName = entry.StatsProfile!.ProfileName, Duration = entry.Duration,
                Speed = entry.Speed, TimeEnd = entry.TimeEnd
            })
            .ToListAsync(cancellationToken);
        return Ranked(rows);
    }

    /// <summary>
    /// A bounded window on PostgreSQL: each public profile's best over the whole hours (one rollup row per
    /// rider-hour, <see cref="StatisticsEntryHour"/>) and over the partial edge hours (entries), merged in memory
    /// with the same order (duration, end, id). A season or custom period then reads rider-hours instead of ranking
    /// every entry in the window, which timed out info-screen panels.
    /// </summary>
    private static async Task<List<LeaderboardRow>> HourlyLeaderboardAsync(StatisticsDbContext storage,
        PublicLeaderboardRequest request, IQueryable<StatisticsEntry> itemEntries, EntryHourWindow window,
        CancellationToken cancellationToken)
    {
        var hours = window.Hours(storage, request.StatisticsItemId, request.FacilityId);
        var fromHours = await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => profile.IsPublic)
            .SelectMany(profile => hours.Where(hour => hour.StatsProfileUserId == profile.UserId)
                    .OrderBy(hour => hour.BestDuration).ThenBy(hour => hour.BestTimeEnd).ThenBy(hour => hour.BestEntryId)
                    .Take(1),
                (profile, hour) => new Candidate(profile.UserId, hour.BestEntryId, hour.BestDuration, hour.BestTimeEnd))
            .ToListAsync(cancellationToken);
        var edges = window.Edges(itemEntries);
        var fromEdges = await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => profile.IsPublic)
            .SelectMany(profile => edges.Where(entry => entry.StatsProfileUserId == profile.UserId)
                    .OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                    .Take(1),
                (profile, entry) => new Candidate(profile.UserId, entry.Id, entry.Duration, entry.TimeEnd))
            .ToListAsync(cancellationToken);

        var winners = fromHours.Concat(fromEdges)
            .GroupBy(candidate => candidate.UserId)
            .Select(group => group.OrderBy(c => c.Duration).ThenBy(c => c.TimeEnd).ThenBy(c => c.EntryId).First())
            .OrderBy(c => c.Duration).ThenBy(c => c.TimeEnd).ThenBy(c => c.EntryId)
            .Take(request.Limit)
            .Select(c => c.EntryId)
            .ToList();
        var details = await storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(entry => winners.Contains(entry.Id))
            .Select(entry => new LeaderboardRow
            {
                EntryId = entry.Id, ProfileName = entry.StatsProfile!.ProfileName, Duration = entry.Duration,
                Speed = entry.Speed, TimeEnd = entry.TimeEnd
            })
            .ToDictionaryAsync(row => row.EntryId, cancellationToken);
        // A winner changed between the reads (recompute) drops out rather than showing a stale row.
        return Ranked(winners.Where(details.ContainsKey).Select(id => details[id]).ToList());
    }

    private sealed record Candidate(Guid UserId, Guid EntryId, TimeSpan Duration, DateTime TimeEnd);

    /// <summary>
    /// Every row with a shorter duration precedes a row in this order, so ranks computed over the returned prefix
    /// equal competition ranks over all winners.
    /// </summary>
    private static List<LeaderboardRow> Ranked(List<LeaderboardRow> rows)
    {
        var ranks = CompetitionRanks(rows, (left, right) => left.Duration == right.Duration);
        for (var index = 0; index < rows.Count; index++) rows[index].Rank = ranks[index];
        return rows;
    }

    private static Task<Results<Ok<PublicLapTotalsDTO>, ValidationProblem, ProblemHttpResult>> GetLapTotals(
        HttpContext http, StatisticsDbContext storage, HybridCache cache, IConfiguration configuration,
        ILoggerFactory loggerFactory, FacilityGate gate, CancellationToken cancellationToken,
        string facilityId, string? from = null, string? to = null, string? limit = null, string? measure = null) =>
        LapTotalsResponseAsync(http, storage, cache, configuration, loggerFactory, gate, cancellationToken,
            (out PublicLapTotalsRequest? request, out Dictionary<string, string[]> errors) =>
                PublicFacilityStatisticsQuery.TryParseLapTotals(facilityId, Query(http), out request, out errors));

    private static Task<Results<Ok<PublicLapTotalsDTO>, ValidationProblem, ProblemHttpResult>> GetAllFacilityLapTotals(
        HttpContext http, StatisticsDbContext storage, HybridCache cache, IConfiguration configuration,
        ILoggerFactory loggerFactory, FacilityGate gate, CancellationToken cancellationToken,
        string? from = null, string? to = null, string? limit = null, string? measure = null) =>
        LapTotalsResponseAsync(http, storage, cache, configuration, loggerFactory, gate, cancellationToken,
            (out PublicLapTotalsRequest? request, out Dictionary<string, string[]> errors) =>
                PublicFacilityStatisticsQuery.TryParseAllFacilityLapTotals(Query(http), out request, out errors));

    private delegate bool LapTotalsParser(out PublicLapTotalsRequest? request, out Dictionary<string, string[]> errors);

    private static async Task<Results<Ok<PublicLapTotalsDTO>, ValidationProblem, ProblemHttpResult>> LapTotalsResponseAsync(
        HttpContext http, StatisticsDbContext storage, HybridCache cache, IConfiguration configuration,
        ILoggerFactory loggerFactory, FacilityGate gate, CancellationToken cancellationToken, LapTotalsParser parse)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Duplicates(http) is { } duplicates) return duplicates;
        if (!parse(out var request, out var errors))
            return TypedResults.ValidationProblem(errors);

        // A hidden facility answers 402; all-facility totals cover only the visible facilities, and their cache keys
        // carry the visibility, so a cached answer never outlives a subscription change.
        var visible = await gate.ScopeAsync(cancellationToken);
        if (request!.FacilityId is { } single && !visible.Allows(single)) return FacilityInactive.Problem();
        var (facilities, scope) = request.FacilityId is { } facility
            ? (FacilityScope.All, facility.ToString("N"))
            : (visible, $"all:{visible.Fingerprint}");
        var logger = loggerFactory.CreateLogger("PublicFacilityStatistics");
        var snapshot = request.To is not null
            ? await LapTotalsAsync(storage, request, facilities, logger, cancellationToken)
            : request.From is { } from
                // Windows running up to now (today, this season) are polled by Today and info screens; a short
                // reuse keeps one grouped pass per window, not one per viewer.
                ? await PublicLeaderboardCache.GetOrComputeLiveAsync(cache, configuration,
                    $"lap-totals:{scope}:{from.UtcTicks}:{request.Measure}:{request.Limit}",
                    token => LapTotalsAsync(storage, request, facilities, logger, token), cancellationToken)
                : await PublicLeaderboardCache.GetOrComputeAsync(cache, configuration,
                    request.FacilityId is null
                        ? $"lap-totals:{scope}:{request.Measure}:{request.Limit}"
                        : $"facility-lap-totals:{scope}:{request.Measure}:{request.Limit}",
                    token => LapTotalsAsync(storage, request, facilities, logger, token), cancellationToken);
        if (snapshot.Problem is { } problem) return TypedResults.Problem(problem, statusCode: 409);
        return TypedResults.Ok(new PublicLapTotalsDTO(snapshot.IsAvailable, snapshot.StatisticsItemId,
            snapshot.Rows.Select(row => new PublicLapTotalsRowDTO(row.Rank, row.ProfileName, row.LapCount, row.TotalDistanceMetres)).ToList()));
    }

    /// <summary>
    /// One grouped pass over the window's valid public laps (<see cref="LapDistance.PerProfileAsync"/>), or the
    /// running totals when there is no window (<see cref="LapDistance.AllTimePerProfileAsync"/>); both also detect
    /// uncountable snapshots. Ranking happens in memory over one row per public profile.
    /// </summary>
    private static async Task<LapTotalsSnapshot> LapTotalsAsync(StatisticsDbContext storage, PublicLapTotalsRequest request,
        FacilityScope facilities, ILogger logger, CancellationToken cancellationToken)
    {
        var items = await LapDistance.FindByNameAsync(storage, LapDistance.DefaultItemName, cancellationToken);
        if (items.Count == 0) return new LapTotalsSnapshot { IsAvailable = false };
        if (items.Count != 1 || !LapDistance.HasCountableDefinition(items[0]))
        {
            logger.LogWarning("The default lap item has ambiguous definitions or an invalid lap distance.");
            return new LapTotalsSnapshot { Problem = "The statistics definition must be corrected before lap totals can be loaded." };
        }

        var item = items[0];
        var entries = Window(PublicEntries(storage, request.FacilityId)
            .Where(entry => entry.StatisticsItemId == item.Id), request.From, request.To).Visible(facilities);
        var totals = request.From is null && request.To is null
            ? await LapDistance.AllTimePerProfileAsync(storage, entries, item, request.FacilityId, facilities, cancellationToken)
            : request.From is { } windowStart && EntryHourWindow.For(storage, windowStart, request.To) is { } window
                ? await LapDistance.WindowPerProfileAsync(storage, window,
                    PublicEntries(storage, request.FacilityId).Where(entry => entry.StatisticsItemId == item.Id).Visible(facilities),
                    item, request.FacilityId, facilities, cancellationToken)
                : await LapDistance.PerProfileAsync(entries, item, cancellationToken);
        if (totals.Any(row => row.Uncountable != 0))
        {
            logger.LogWarning("Lap entries at facility {FacilityId} (none: all facilities) have missing or invalid distance snapshots.", request.FacilityId);
            return new LapTotalsSnapshot { Problem = "Lap distance snapshots require correction before lap totals can be loaded." };
        }

        var counted = totals.Where(row => row.Count > 0).ToList();
        var names = await LapDistance.NamesAsync(storage, counted.Select(row => row.UserId).ToList(), cancellationToken);
        var named = counted.Where(row => names.ContainsKey(row.UserId))
            .Select(row => (Totals: row, Name: names[row.UserId]));
        var ordered = request.Measure == PublicLapTotalsMeasure.Distance
            ? named.OrderByDescending(row => row.Totals.Distance).ThenByDescending(row => row.Totals.Count)
            : named.OrderByDescending(row => row.Totals.Count).ThenByDescending(row => row.Totals.Distance);
        var rows = ordered.ThenBy(row => row.Name, StringComparer.Ordinal).ThenBy(row => row.Totals.UserId)
            .Take(request.Limit).ToList();
        var ranks = request.Measure == PublicLapTotalsMeasure.Distance
            ? CompetitionRanks(rows, (left, right) => left.Totals.Distance == right.Totals.Distance)
            : CompetitionRanks(rows, (left, right) => left.Totals.Count == right.Totals.Count);
        return new LapTotalsSnapshot
        {
            IsAvailable = true,
            StatisticsItemId = item.Id,
            Rows = rows.Select((row, index) => new LapTotalsRow
            {
                Rank = ranks[index], ProfileName = row.Name, LapCount = row.Totals.Count, TotalDistanceMetres = row.Totals.Distance
            }).ToList()
        };
    }

    // Cached through HybridCache (System.Text.Json with reference preservation): plain classes with
    // settable properties rather than positional records.
    internal sealed class LeaderboardRow
    {
        public int Rank { get; set; }
        public Guid EntryId { get; set; }
        public string ProfileName { get; set; } = "";
        public TimeSpan Duration { get; set; }
        public double Speed { get; set; }
        public DateTime TimeEnd { get; set; }
    }

    internal sealed class LapTotalsSnapshot
    {
        public bool IsAvailable { get; set; }
        public Guid? StatisticsItemId { get; set; }
        public string? Problem { get; set; }
        public List<LapTotalsRow> Rows { get; set; } = [];
    }

    internal sealed class LapTotalsRow
    {
        public int Rank { get; set; }
        public string ProfileName { get; set; } = "";
        public long LapCount { get; set; }
        public double TotalDistanceMetres { get; set; }
    }

    private static IQueryable<StatisticsEntry> PublicEntries(StatisticsDbContext storage, Guid facilityId) =>
        PublicEntries(storage).Where(entry => entry.FacilityId == facilityId);

    private static IQueryable<StatisticsEntry> PublicEntries(StatisticsDbContext storage, Guid? facilityId) =>
        facilityId is { } facility ? PublicEntries(storage, facility) : PublicEntries(storage);

    private static IQueryable<StatisticsEntry> PublicEntries(StatisticsDbContext storage) =>
        storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => entry.IsValid &&
            entry.StatsProfile != null && entry.StatsProfile.IsPublic);

    private static IQueryable<StatisticsEntry> Window(IQueryable<StatisticsEntry> entries, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start)
        {
            var bound = start.UtcDateTime;
            entries = entries.Where(entry => entry.TimeEnd >= bound);
        }
        if (to is { } end)
        {
            var bound = end.UtcDateTime;
            entries = entries.Where(entry => entry.TimeEnd < bound);
        }
        return entries;
    }

    /// <summary>
    /// Contributor durations per Multi entry, in completion order, using the same contributor window as
    /// <c>StatisticsService.ReadMultiContributorValidityAsync</c>: parent-configuration entries of the same
    /// transponder and facility inside the Multi entry's span. One bounded query for at most the page's
    /// Multi entries times their repetitions. A window that no longer has exactly the configured number of
    /// valid contributors yields no splits rather than misleading ones.
    /// </summary>
    private static async Task<Dictionary<Guid, IReadOnlyList<TimeSpan>>> MultiSplits(StatisticsDbContext storage,
        Guid[] multiIds, CancellationToken cancellationToken)
    {
        if (multiIds.Length == 0) return [];
        var contributors = await (
            from multi in storage.Set<StatisticsEntry>().AsNoTracking()
            where multiIds.Contains(multi.Id)
            join config in storage.Set<MultiStatisticsItemConfig>() on multi.StatisticsItemConfigId equals config.Id
            join parent in storage.Set<StatisticsEntry>() on config.ParentConfigId equals parent.StatisticsItemConfigId
            where parent.StatisticsItemId == config.ParentConfig.StatisticsItemId
                && parent.TransponderId == multi.TransponderId
                && parent.FacilityId == multi.FacilityId
                && parent.TimeStart >= multi.TimeStart && parent.TimeEnd <= multi.TimeEnd
            select new { MultiId = multi.Id, config.Repetitions, parent.Id, parent.Duration, parent.TimeEnd, parent.IsValid })
            .ToListAsync(cancellationToken);
        return contributors.GroupBy(row => row.MultiId)
            .Where(group => group.Count() == group.First().Repetitions && group.All(row => row.IsValid))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<TimeSpan>)group
                .OrderBy(row => row.TimeEnd).ThenBy(row => row.Id).Select(row => row.Duration).ToList());
    }

    private static int[] CompetitionRanks<T>(IReadOnlyList<T> rows, Func<T, T, bool> tied)
    {
        var ranks = new int[rows.Count];
        for (var index = 0; index < rows.Count; index++)
            ranks[index] = index > 0 && tied(rows[index - 1], rows[index]) ? ranks[index - 1] : index + 1;
        return ranks;
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static ValidationProblem? Duplicates(HttpContext http)
    {
        var duplicates = http.Request.Query.Where(pair => pair.Value.Count != 1)
            .ToDictionary(pair => pair.Key, _ => new[] { "Supply this query parameter exactly once." });
        return duplicates.Count == 0 ? null : TypedResults.ValidationProblem(duplicates);
    }

    private static Dictionary<string, string?> Query(HttpContext http) =>
        http.Request.Query.ToDictionary(pair => pair.Key, pair => (string?)pair.Value[0]);

    // JSON cannot carry NaN or infinity; a degenerate stored speed must not break the whole panel.
    internal static double FiniteSpeed(double speed) => double.IsFinite(speed) ? speed : 0d;
}

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Facility-scoped reads for info screens. Latest results and leaderboards are anonymous inside the cluster only
/// (<see cref="OutsideCallers"/>); lap totals are open to anyone, as on the Today page. Only valid entries of currently linked public
/// profiles count. Quantities are SI (seconds, metres, metres per second) and times are UTC.
/// See api/statistics-public-contract.md.
/// </summary>
internal static class PublicFacilityStatisticsEndpoints
{
    internal static void MapPublicFacilityStatisticsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/public/facilities/{facilityId}");
        group.MapGet("/latest", GetLatest).RequireAuthorization(OutsideCallers.SignedInPolicy).WithName("GetPublicFacilityLatestEntries")
            .WithSummary("Get the newest valid public entries for an item at a facility; speed in m/s, distance in metres")
            .ProducesProblem(400).ProducesProblem(402);
        group.MapGet("/leaderboard", GetLeaderboard).RequireAuthorization(OutsideCallers.SignedInPolicy).WithName("GetPublicFacilityLeaderboard")
            .WithSummary("Get each public rider's best entry for an item at a facility in a UTC window, with competition ranks")
            .ProducesProblem(400).ProducesProblem(402);
        group.MapGet("/lap-totals", GetLapTotals).AllowAnonymous().WithName("GetPublicFacilityLapTotals")
            .WithSummary("Get valid lap counts (each facility's lap from its layout) and summed distance in metres per public rider at a facility in a UTC window")
            .ProducesProblem(400).ProducesProblem(402).ProducesProblem(409).ProducesProblem(503);

        endpoints.MapGet("/public/lap-totals", GetAllFacilityLapTotals).AllowAnonymous().WithName("GetPublicLapTotals")
            .WithSummary("Get valid lap counts (each facility's lap from its layout) and summed distance in metres per public rider across all facilities in a UTC window")
            .ProducesProblem(400).ProducesProblem(409).ProducesProblem(503);
    }

    // Explicit string parameters document the wire contract in OpenAPI/NSwag; parsing uses the raw
    // single-valued query so malformed or duplicate values produce a 400 ValidationProblem.
    private static async Task<Results<Ok<PublicLatestEntriesDTO>, ValidationProblem, ProblemHttpResult>> GetLatest(
        HttpContext http, StatisticsDbContext storage, StatisticsKeyCache keys, FacilityGate gate, OfficialStartGate official,
        FacilityLaps laps, ILoggerFactory loggerFactory, TimeProvider clock, CancellationToken cancellationToken,
        string facilityId, string? itemId = null, string? limit = null, string? durationBelow = null, string? durationAbove = null,
        string? excludeDernyPaced = null, string? timeZone = null, string? riderDayBest = null, string? riderLapCount = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Duplicates(http) is { } duplicates) return duplicates;
        if (!PublicFacilityStatisticsQuery.TryParseLatest(facilityId, Query(http), out var request, out var errors))
            return TypedResults.ValidationProblem(errors);
        if (!await gate.AllowsAsync(request!.FacilityId, cancellationToken)) return FacilityInactive.Problem();

        // Constant keys, so the newest rows are read in order from the (facility, item, time) index instead of
        // sorting every entry of the item at the facility.
        if (await keys.FacilityKeyAsync(storage, request!.FacilityId, cancellationToken) is not { } facilityKey ||
            await keys.ItemKeyAsync(storage, request.StatisticsItemId, cancellationToken) is not { } itemKey)
            return TypedResults.Ok(new PublicLatestEntriesDTO([]));
        // A threshold and the derny filter are residual filters on the same index walk.
        var scoped = PublicEntries(storage).Where(entry => entry.FacilityKey == facilityKey && entry.StatisticsItemKey == itemKey);
        if (request.ExcludeDernyPaced) scoped = scoped.Where(entry => !entry.DernyPaced);
        var starts = await official.StartsAsync(storage, cancellationToken);
        scoped = starts.Official(scoped);
        var rows = await Inside(scoped, request.Threshold)
            .OrderByDescending(entry => entry.TimeEnd).ThenByDescending(entry => entry.Id)
            .Take(request.Limit)
            .Select(entry => new
            {
                entry.Id, UserId = entry.StatsProfileUserId!.Value, entry.StatsProfile!.ProfileName, entry.Duration, entry.Speed,
                entry.DistanceMetres, entry.TimeEnd, entry.LeaderboardExclusion, entry.DernyPaced, IsMulti = entry.StatisticsItemConfig is MultiStatisticsItemConfig
            })
            .ToListAsync(cancellationToken);
        var splits = await MultiSplits(storage, rows.Where(row => row.IsMulti).Select(row => row.Id).ToArray(), cancellationToken);
        var intermediates = await IntermediateTimes.ForEntriesAsync(storage,
            rows.Where(row => !row.IsMulti).Select(row => row.Id).ToArray(), cancellationToken);
        var today = PublicHighlights.Today(request.TimeZone, clock);
        var birthdays = await PublicHighlights.BirthdaysAsync(storage, rows.Select(row => row.UserId), today, cancellationToken);
        // The day's best counts every valid public entry of the item at the facility today (the derny filter applies,
        // the threshold does not): a bounded walk of today's slice of the same index. Only asked when a row is today's.
        // A time in a period left out of leaderboards is never the day's best, so it is never compared with it either.
        TimeSpan? dayBest = null;
        if (today is { } day && rows.Any(row => row.TimeEnd >= day.StartUtc && row.TimeEnd < day.EndUtc))
            dayBest = await scoped.Where(entry => entry.LeaderboardExclusion == LeaderboardExclusionKind.None && entry.TimeEnd >= day.StartUtc && entry.TimeEnd < day.EndUtc)
                .MinAsync(entry => (TimeSpan?)entry.Duration, cancellationToken);
        // Each shown rider's day (best today, running laps today) only on rows from today; older rows get null, so both
        // columns mean the same day and the reads stay inside today's slice of the (facility, item, time) index.
        var todayRows = today is { } riderDay
            ? rows.Where(row => row.TimeEnd >= riderDay.StartUtc && row.TimeEnd < riderDay.EndUtc).Select(row => (row.Id, row.UserId, row.TimeEnd)).ToList()
            : [];
        var todayIds = todayRows.Select(row => row.Id).ToHashSet();
        var riders = todayRows.Select(row => row.UserId).Distinct().ToArray();
        Dictionary<Guid, TimeSpan>? riderBests = null;
        if (request.RiderDayBest && today is { } bestDay && riders.Length > 0)
            riderBests = await scoped
                .Where(entry => entry.TimeEnd >= bestDay.StartUtc && entry.TimeEnd < bestDay.EndUtc && riders.Contains(entry.StatsProfileUserId!.Value))
                .GroupBy(entry => entry.StatsProfileUserId!.Value)
                .Select(group => new { UserId = group.Key, Best = group.Min(entry => entry.Duration) })
                .ToDictionaryAsync(row => row.UserId, row => row.Best, cancellationToken);
        var riderLaps = request.RiderLapCount && today is { } lapDay && riders.Length > 0
            ? await RiderLapsTodayAsync(storage, keys, laps, starts, request.FacilityId, facilityKey, lapDay, todayRows,
                loggerFactory.CreateLogger("VeloTime.Module.Statistics.Api.PublicFacilityStatistics"), cancellationToken)
            : null;
        return TypedResults.Ok(new PublicLatestEntriesDTO(rows.Select(row => new PublicLatestEntryDTO(
            row.Id, row.ProfileName, row.Duration, FiniteSpeed(row.Speed), row.DistanceMetres, Utc(row.TimeEnd),
            splits.GetValueOrDefault(row.Id, []), birthdays.Contains(row.UserId),
            dayBest is { } best && row.LeaderboardExclusion == LeaderboardExclusionKind.None && row.Duration <= best && today is { } shown && row.TimeEnd >= shown.StartUtc && row.TimeEnd < shown.EndUtc,
            row.DernyPaced)
        {
            Intermediates = intermediates.GetValueOrDefault(row.Id, []),
            RiderDayBest = riderBests is not null && todayIds.Contains(row.Id) && riderBests.TryGetValue(row.UserId, out var riderBest)
                ? riderBest : null,
            RiderLapCount = riderLaps is not null && riderLaps.TryGetValue(row.Id, out var lapCount) ? lapCount : null
        }).ToList()));
    }

    /// <summary>
    /// A running lap count per row from today: the rider's valid laps (the facility's lap item) at the facility today up
    /// to and including the row's end, counted like lap totals (official start applies, derny-paced laps count). One
    /// range read of today's slice of the (facility, lap item, time) index for the riders on those rows, with constant
    /// keys. Null when the facility's lap cannot be resolved; the panel still loads.
    /// </summary>
    private static async Task<Dictionary<Guid, long>?> RiderLapsTodayAsync(StatisticsDbContext storage, StatisticsKeyCache keys,
        FacilityLaps laps, OfficialStarts official, Guid facilityId, int facilityKey, PublicHighlights.LocalDay day,
        List<(Guid Id, Guid UserId, DateTime TimeEnd)> rows, ILogger logger, CancellationToken cancellationToken)
    {
        StatisticsItem? item;
        try { item = await LapDistance.LapItemAsync(laps, facilityId, FacilityScope.All, cancellationToken); }
        catch (FacilityLapsUnavailableException exception)
        {
            logger.LogWarning(exception, "Latest entries could not resolve the facility lap for rider lap counts.");
            return null;
        }
        if (item is null || await keys.ItemKeyAsync(storage, item.Id, cancellationToken) is not { } lapKey) return null;
        var to = rows.Max(row => row.TimeEnd);
        var riders = rows.Select(row => row.UserId).Distinct().ToArray();
        var ends = await official.Official(PublicEntries(storage)
                .Where(entry => entry.FacilityKey == facilityKey && entry.StatisticsItemKey == lapKey &&
                    entry.TimeEnd >= day.StartUtc && entry.TimeEnd <= to && riders.Contains(entry.StatsProfileUserId!.Value)))
            .Select(entry => new { UserId = entry.StatsProfileUserId!.Value, entry.TimeEnd })
            .ToListAsync(cancellationToken);
        var byRider = ends.GroupBy(end => end.UserId).ToDictionary(group => group.Key, group => group.Select(end => end.TimeEnd).ToList());
        return rows.ToDictionary(row => row.Id, row => byRider.TryGetValue(row.UserId, out var times)
            ? times.LongCount(time => time <= row.TimeEnd)
            : 0L);
    }

    private static async Task<Results<Ok<PublicLeaderboardDTO>, ValidationProblem, ProblemHttpResult>> GetLeaderboard(
        HttpContext http, StatisticsDbContext storage, HybridCache cache, IConfiguration configuration, FacilityGate gate,
        OfficialStartGate official, TimeProvider clock, CancellationToken cancellationToken,
        string facilityId, string? itemId = null, string? from = null, string? to = null, string? limit = null,
        string? durationBelow = null, string? durationAbove = null, string? excludeDernyPaced = null, string? timeZone = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Duplicates(http) is { } duplicates) return duplicates;
        if (!PublicFacilityStatisticsQuery.TryParseLeaderboard(facilityId, Query(http), out var request, out var errors))
            return TypedResults.ValidationProblem(errors);
        if (!await gate.AllowsAsync(request!.FacilityId, cancellationToken)) return FacilityInactive.Problem();

        // All-time boards change slowly and are polled by every screen showing them; windowed boards
        // (today, this season) stay live.
        var starts = await official.StartsAsync(storage, cancellationToken);
        var rows = request!.From is null && request.To is null
            ? await PublicLeaderboardCache.GetOrComputeAsync(cache, configuration,
                $"facility-leaderboard:{request.FacilityId:N}:{request.StatisticsItemId:N}:{request.Limit}{ThresholdKey(request.Threshold)}{(request.ExcludeDernyPaced ? ":unpaced" : "")}{starts.Fingerprint}",
                token => LeaderboardAsync(storage, request, starts, token), cancellationToken)
            : await LeaderboardAsync(storage, request, starts, cancellationToken);
        // Birthdays are read after the cache, so a cached board still flags today's riders.
        var birthdays = await PublicHighlights.BirthdaysAsync(storage, rows.Select(row => row.UserId),
            PublicHighlights.Today(request.TimeZone, clock), cancellationToken);
        return TypedResults.Ok(new PublicLeaderboardDTO(rows.Select(row => new PublicLeaderboardRowDTO(
            row.Rank, row.EntryId, row.ProfileName, row.Duration, FiniteSpeed(row.Speed), Utc(row.TimeEnd),
            birthdays.Contains(row.UserId), row.DernyPaced)).ToList()));
    }

    /// <summary>
    /// Each public rider's best at the facility, all time or in the window, from one probe per rider
    /// (<see cref="RiderBest"/>): the same cost for today, a custom period, a season or all time.
    /// </summary>
    private static async Task<List<LeaderboardRow>> LeaderboardAsync(StatisticsDbContext storage,
        PublicLeaderboardRequest request, OfficialStarts official, CancellationToken cancellationToken)
    {
        var bests = await RiderBest.PerRiderAsync(storage, request.StatisticsItemId, request.FacilityId, FacilityScope.All,
            official, request.Limit, cancellationToken, request.From?.UtcDateTime, request.To?.UtcDateTime,
            Seconds(request.Threshold?.Below), Seconds(request.Threshold?.Above), request.ExcludeDernyPaced);
        return Ranked(bests.Select(best => new LeaderboardRow
        {
            EntryId = best.EntryId, UserId = best.UserId, ProfileName = best.ProfileName, Duration = best.Duration, Speed = best.Speed,
            TimeEnd = best.TimeEnd, DernyPaced = best.DernyPaced
        }).ToList());
    }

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
        ILoggerFactory loggerFactory, FacilityGate gate, OfficialStartGate official, FacilityLaps laps, FacilitySports sports,
        TimeProvider clock, CancellationToken cancellationToken,
        string facilityId, string? from = null, string? to = null, string? limit = null, string? measure = null, string? timeZone = null) =>
        LapTotalsResponseAsync(http, storage, cache, configuration, loggerFactory, gate, official, laps, sports, clock, cancellationToken,
            (out PublicLapTotalsRequest? request, out Dictionary<string, string[]> errors) =>
                PublicFacilityStatisticsQuery.TryParseLapTotals(facilityId, Query(http), out request, out errors));

    private static Task<Results<Ok<PublicLapTotalsDTO>, ValidationProblem, ProblemHttpResult>> GetAllFacilityLapTotals(
        HttpContext http, StatisticsDbContext storage, HybridCache cache, IConfiguration configuration,
        ILoggerFactory loggerFactory, FacilityGate gate, OfficialStartGate official, FacilityLaps laps, FacilitySports sports,
        TimeProvider clock, CancellationToken cancellationToken,
        string? from = null, string? to = null, string? limit = null, string? measure = null, string? sport = null) =>
        LapTotalsResponseAsync(http, storage, cache, configuration, loggerFactory, gate, official, laps, sports, clock, cancellationToken,
            (out PublicLapTotalsRequest? request, out Dictionary<string, string[]> errors) =>
                PublicFacilityStatisticsQuery.TryParseAllFacilityLapTotals(Query(http), out request, out errors));

    private delegate bool LapTotalsParser(out PublicLapTotalsRequest? request, out Dictionary<string, string[]> errors);

    private static async Task<Results<Ok<PublicLapTotalsDTO>, ValidationProblem, ProblemHttpResult>> LapTotalsResponseAsync(
        HttpContext http, StatisticsDbContext storage, HybridCache cache, IConfiguration configuration,
        ILoggerFactory loggerFactory, FacilityGate gate, OfficialStartGate official, FacilityLaps laps, FacilitySports sports,
        TimeProvider clock, CancellationToken cancellationToken, LapTotalsParser parse)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Duplicates(http) is { } duplicates) return duplicates;
        if (!parse(out var request, out var errors))
            return TypedResults.ValidationProblem(errors);

        // A hidden facility answers 402; all-facility totals cover only the visible facilities, and their cache keys
        // carry the visibility, so a cached answer never outlives a subscription change.
        var visible = await gate.ScopeAsync(cancellationToken);
        if (request!.FacilityId is { } single && !visible.Allows(single)) return FacilityInactive.Problem();
        if (!await gate.AllowsWindowAsync(request.FacilityId, request.From, request.To, cancellationToken)) return SignedOutWindow.Problem();
        if (!SportFilter.TryParse(request.Sport, out var sport)) return SportFilter.UnknownSport();
        var logger = loggerFactory.CreateLogger("VeloTime.Module.Statistics.Api.PublicFacilityStatistics");
        if (request.FacilityId is null)
        {
            // A sport keeps the visible facilities currently in it; the narrowed scope's fingerprint keys the cache.
            try { visible = await visible.NarrowAsync(sports, sport, cancellationToken); }
            catch (FacilityLapsUnavailableException exception)
            {
                logger.LogWarning(exception, "Lap totals could not resolve the facilities' sports.");
                return LapDistance.LapsUnavailable();
            }
        }
        var (facilities, scope) = request.FacilityId is { } facility
            ? (FacilityScope.All, facility.ToString("N"))
            : (visible, $"all:{visible.Fingerprint}");
        var starts = await official.StartsAsync(storage, cancellationToken);
        LapTotalsSnapshot snapshot;
        try
        {
            snapshot = request.To is not null
            ? await LapTotalsAsync(storage, laps, request, facilities, starts, logger, cancellationToken)
            : request.From is { } from
                // Windows running up to now (today, this season) are polled by Today and info screens; a short
                // reuse keeps one grouped pass per window, not one per viewer.
                ? await PublicLeaderboardCache.GetOrComputeLiveAsync(cache, configuration,
                    $"lap-totals:{scope}:{from.UtcTicks}:{request.Measure}:{request.Limit}{starts.Fingerprint}",
                    token => LapTotalsAsync(storage, laps, request, facilities, starts, logger, token), cancellationToken)
                : await PublicLeaderboardCache.GetOrComputeAsync(cache, configuration,
                    request.FacilityId is null
                        ? $"lap-totals:{scope}:{request.Measure}:{request.Limit}{starts.Fingerprint}"
                        : $"facility-lap-totals:{scope}:{request.Measure}:{request.Limit}{starts.Fingerprint}",
                    token => LapTotalsAsync(storage, laps, request, facilities, starts, logger, token), cancellationToken);
        }
        catch (FacilityLapsUnavailableException exception)
        {
            logger.LogWarning(exception, "Lap totals could not resolve the facility laps.");
            return LapDistance.LapsUnavailable();
        }
        if (snapshot.Problem is { } problem) return TypedResults.Problem(problem, statusCode: 409);
        var birthdays = await PublicHighlights.BirthdaysAsync(storage, snapshot.Rows.Select(row => row.UserId),
            PublicHighlights.Today(request.TimeZone, clock), cancellationToken);
        return TypedResults.Ok(new PublicLapTotalsDTO(snapshot.IsAvailable, snapshot.StatisticsItemId,
            snapshot.Rows.Select(row => new PublicLapTotalsRowDTO(row.Rank, row.ProfileName, row.LapCount, row.TotalDistanceMetres,
                birthdays.Contains(row.UserId))).ToList()));
    }

    /// <summary>
    /// One grouped pass over the window's valid public laps (<see cref="LapDistance.PerProfileAsync"/>), or the
    /// running totals when there is no window (<see cref="LapDistance.AllTimePerProfileAsync"/>); both also detect
    /// uncountable snapshots. Ranking happens in memory over one row per public profile.
    /// </summary>
    private static async Task<LapTotalsSnapshot> LapTotalsAsync(StatisticsDbContext storage, FacilityLaps laps,
        PublicLapTotalsRequest request, FacilityScope facilities, OfficialStarts official, ILogger logger,
        CancellationToken cancellationToken)
    {
        if (await LapDistance.LapItemAsync(laps, request.FacilityId, facilities, cancellationToken) is not { } item)
            return new LapTotalsSnapshot { IsAvailable = false };

        var entries = official.Official(Window(PublicEntries(storage, request.FacilityId)
            .Where(entry => entry.StatisticsItem.Id == item.Id), request.From, request.To).Visible(facilities));
        var totals = request.From is null && request.To is null
            ? await LapDistance.AllTimePerProfileAsync(storage, entries, item, request.FacilityId, facilities, official, cancellationToken)
            : request.From is { } windowStart && EntryHourWindow.For(storage, windowStart, request.To) is { } window
                ? await LapDistance.WindowPerProfileAsync(storage, window,
                    PublicEntries(storage, request.FacilityId).Where(entry => entry.StatisticsItem.Id == item.Id).Visible(facilities),
                    item, request.FacilityId, facilities, official, cancellationToken)
                : await LapDistance.PerProfileAsync(entries, cancellationToken);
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
                Rank = ranks[index], UserId = row.Totals.UserId, ProfileName = row.Name, LapCount = row.Totals.Count, TotalDistanceMetres = row.Totals.Distance
            }).ToList()
        };
    }

    // Cached through HybridCache (System.Text.Json with reference preservation): plain classes with
    // settable properties rather than positional records.
    internal sealed class LeaderboardRow
    {
        public int Rank { get; set; }
        public Guid EntryId { get; set; }
        public Guid UserId { get; set; }
        public string ProfileName { get; set; } = "";
        public TimeSpan Duration { get; set; }
        public double Speed { get; set; }
        public DateTime TimeEnd { get; set; }
        public bool DernyPaced { get; set; }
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
        public Guid UserId { get; set; }
        public string ProfileName { get; set; } = "";
        public long LapCount { get; set; }
        public double TotalDistanceMetres { get; set; }
    }

    private static IQueryable<StatisticsEntry> PublicEntries(StatisticsDbContext storage, Guid facilityId) =>
        PublicEntries(storage).Where(entry => entry.Facility.Id == facilityId);

    private static IQueryable<StatisticsEntry> PublicEntries(StatisticsDbContext storage, Guid? facilityId) =>
        facilityId is { } facility ? PublicEntries(storage, facility) : PublicEntries(storage);

    private static IQueryable<StatisticsEntry> PublicEntries(StatisticsDbContext storage) =>
        storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => entry.IsValid &&
            entry.StatsProfile != null && entry.StatsProfile.IsPublic);

    /// <summary>Entries with a duration strictly inside the threshold (none: all entries).</summary>
    private static IQueryable<StatisticsEntry> Inside(IQueryable<StatisticsEntry> entries, PublicDurationThreshold? threshold)
    {
        if (Seconds(threshold?.Below) is { } below) entries = entries.Where(entry => entry.Duration < below);
        if (Seconds(threshold?.Above) is { } above) entries = entries.Where(entry => entry.Duration > above);
        return entries;
    }

    private static TimeSpan? Seconds(double? seconds) => seconds is { } value ? TimeSpan.FromSeconds(value) : null;

    private static string ThresholdKey(PublicDurationThreshold? threshold) => threshold is null || threshold.IsEmpty
        ? ""
        : $":below={Seconds(threshold.Below)?.Ticks}:above={Seconds(threshold.Above)?.Ticks}";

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
            join config in storage.Set<MultiStatisticsItemConfig>() on multi.StatisticsItemConfigKey equals config.Key
            join parent in storage.Set<StatisticsEntry>() on config.ParentConfig.Key equals parent.StatisticsItemConfigKey
            where parent.StatisticsItemKey == config.ParentConfig.StatisticsItem.Key
                && parent.TransponderId == multi.TransponderId
                && parent.FacilityKey == multi.FacilityKey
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

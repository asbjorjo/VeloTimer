using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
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
            .ProducesProblem(400);
        group.MapGet("/leaderboard", GetLeaderboard).WithName("GetPublicFacilityLeaderboard")
            .WithSummary("Get each public rider's best entry for an item at a facility in a UTC window, with competition ranks")
            .ProducesProblem(400);
        group.MapGet("/lap-totals", GetLapTotals).WithName("GetPublicFacilityLapTotals")
            .WithSummary("Get valid default-lap counts and summed distance in metres per public rider at a facility in a UTC window")
            .ProducesProblem(400).ProducesProblem(409);
    }

    // Explicit string parameters document the wire contract in OpenAPI/NSwag; parsing uses the raw
    // single-valued query so malformed or duplicate values produce a 400 ValidationProblem.
    private static async Task<Results<Ok<PublicLatestEntriesDTO>, ValidationProblem>> GetLatest(
        HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken,
        string facilityId, string? itemId = null, string? limit = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Duplicates(http) is { } duplicates) return duplicates;
        if (!PublicFacilityStatisticsQuery.TryParseLatest(facilityId, Query(http), out var request, out var errors))
            return TypedResults.ValidationProblem(errors);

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

    private static async Task<Results<Ok<PublicLeaderboardDTO>, ValidationProblem>> GetLeaderboard(
        HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken,
        string facilityId, string? itemId = null, string? from = null, string? to = null, string? limit = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Duplicates(http) is { } duplicates) return duplicates;
        if (!PublicFacilityStatisticsQuery.TryParseLeaderboard(facilityId, Query(http), out var request, out var errors))
            return TypedResults.ValidationProblem(errors);

        var entries = Window(PublicEntries(storage, request!.FacilityId)
            .Where(entry => entry.StatisticsItemId == request.StatisticsItemId), request.From, request.To);
        // As in Hall of Fame, the correlated per-profile Take(1) translates to ROW_NUMBER() OVER
        // (PARTITION BY profile ...) filtered to row 1, so only the top-N winners are materialized.
        var winners = storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => profile.IsPublic)
            .SelectMany(profile => entries.Where(entry => entry.StatsProfileUserId == profile.UserId)
                    .OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                    .Take(1),
                (profile, entry) => new { profile.ProfileName, entry.Id, entry.Duration, entry.Speed, entry.TimeEnd });
        var rows = await winners.OrderBy(winner => winner.Duration)
            .ThenBy(winner => winner.TimeEnd).ThenBy(winner => winner.Id)
            .Take(request.Limit)
            .ToListAsync(cancellationToken);
        // Every row with a shorter duration precedes a row in this order, so ranks computed over the
        // returned prefix equal competition ranks over all winners.
        var ranks = CompetitionRanks(rows, (left, right) => left.Duration == right.Duration);
        return TypedResults.Ok(new PublicLeaderboardDTO(rows.Select((row, index) => new PublicLeaderboardRowDTO(
            ranks[index], row.Id, row.ProfileName, row.Duration, FiniteSpeed(row.Speed), Utc(row.TimeEnd))).ToList()));
    }

    private static async Task<Results<Ok<PublicLapTotalsDTO>, ValidationProblem, ProblemHttpResult>> GetLapTotals(
        HttpContext http, StatisticsDbContext storage, ILoggerFactory loggerFactory, CancellationToken cancellationToken,
        string facilityId, string? from = null, string? to = null, string? limit = null, string? measure = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (Duplicates(http) is { } duplicates) return duplicates;
        if (!PublicFacilityStatisticsQuery.TryParseLapTotals(facilityId, Query(http), out var request, out var errors))
            return TypedResults.ValidationProblem(errors);

        var items = await LapDistance.FindByNameAsync(storage, LapDistance.DefaultItemName, cancellationToken);
        if (items.Count == 0) return TypedResults.Ok(new PublicLapTotalsDTO(false, null, []));
        var logger = loggerFactory.CreateLogger("PublicFacilityStatistics");
        if (items.Count != 1 || !LapDistance.HasCountableDefinition(items[0]))
        {
            logger.LogWarning("The default lap item has ambiguous definitions or an invalid lap distance.");
            return TypedResults.Problem("The statistics definition must be corrected before lap totals can be loaded.", statusCode: 409);
        }

        var item = items[0];
        var entries = Window(PublicEntries(storage, request!.FacilityId)
            .Where(entry => entry.StatisticsItemId == item.Id), request.From, request.To);
        if (await LapDistance.Uncountable(entries, item).AnyAsync(cancellationToken))
        {
            logger.LogWarning("Lap entries at facility {FacilityId} have missing or invalid distance snapshots.", request.FacilityId);
            return TypedResults.Problem("Lap distance snapshots require correction before lap totals can be loaded.", statusCode: 409);
        }

        var fallback = LapDistance.Fallback(item);
        var totals = LapDistance.Countable(entries, item)
            .GroupBy(entry => new { entry.StatsProfileUserId, entry.StatsProfile!.ProfileName })
            .Select(group => new
            {
                group.Key.StatsProfileUserId, group.Key.ProfileName, Count = group.LongCount(),
                Distance = group.Sum(entry => entry.DistanceMetres ?? fallback)
            });
        var ordered = request.Measure == PublicLapTotalsMeasure.Distance
            ? totals.OrderByDescending(row => row.Distance).ThenByDescending(row => row.Count)
            : totals.OrderByDescending(row => row.Count).ThenByDescending(row => row.Distance);
        var rows = await ordered.ThenBy(row => row.ProfileName).ThenBy(row => row.StatsProfileUserId)
            .Take(request.Limit)
            .ToListAsync(cancellationToken);
        var ranks = request.Measure == PublicLapTotalsMeasure.Distance
            ? CompetitionRanks(rows, (left, right) => left.Distance == right.Distance)
            : CompetitionRanks(rows, (left, right) => left.Count == right.Count);
        return TypedResults.Ok(new PublicLapTotalsDTO(true, item.Id, rows.Select((row, index) =>
            new PublicLapTotalsRowDTO(ranks[index], row.ProfileName, row.Count, row.Distance)).ToList()));
    }

    private static IQueryable<StatisticsEntry> PublicEntries(StatisticsDbContext storage, Guid facilityId) =>
        storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => entry.IsValid && entry.FacilityId == facilityId &&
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

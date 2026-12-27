using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

internal static class BestStatisticsResultsEndpoints
{
    internal static void MapBestStatisticsResultsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/best-results", GetBestResults)
            .AllowAnonymous()
            .WithName("GetBestStatisticsResults")
            .WithSummary("Get the fastest public result per statistics item; speed is in km/h")
            .ProducesProblem(400).ProducesProblem(402).ProducesProblem(503);
    }

    private static async Task<Results<Ok<IReadOnlyList<BestStatisticsResultDTO>>, ProblemHttpResult>> GetBestResults(
        StatisticsDbContext storage, FacilityGate gate, OfficialStartGate official, FacilitySports sports, HybridCache cache, IConfiguration configuration,
        CancellationToken cancellationToken, Guid? facilityId = null, DateTimeOffset? from = null, DateTimeOffset? to = null, string? sport = null)
    {
        if (!SportFilter.TryParse(sport, out var selected)) return SportFilter.UnknownSport();
        if (facilityId == Guid.Empty || (from.HasValue && to.HasValue && from >= to))
            return TypedResults.Problem(detail: "Provide a nonempty facility ID and a time range with from before to.", statusCode: 400);

        var entries = storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(entry => entry.IsValid && entry.LeaderboardExclusion == LeaderboardExclusionKind.None && entry.StatsProfile != null && entry.StatsProfile.IsPublic);
        var visible = await gate.ScopeAsync(cancellationToken);
        if (facilityId is { } single && !visible.Allows(single)) return FacilityInactive.Problem();
        if (!await gate.AllowsWindowAsync(facilityId, from, to, cancellationToken)) return SignedOutWindow.Problem();
        if (facilityId.HasValue)
            entries = entries.Where(entry => entry.Facility.Id == facilityId.Value);
        else
        {
            try { visible = await visible.NarrowAsync(sports, selected, cancellationToken); }
            catch (FacilityLapsUnavailableException) { return LapDistance.LapsUnavailable(); }
        }
        entries = entries.Visible(visible);
        var starts = await official.StartsAsync(storage, cancellationToken);
        entries = starts.Official(entries);
        if (from.HasValue)
        {
            var start = from.Value.UtcDateTime;
            entries = entries.Where(entry => entry.TimeEnd >= start);
        }
        if (to.HasValue)
        {
            var end = to.Value.UtcDateTime;
            entries = entries.Where(entry => entry.TimeEnd < end);
        }

        // A window running up to now (Today) is polled by every open front page; a short reuse keeps one grouped pass
        // per window and facility scope, not one per viewer. The key carries the visibility, like lap totals.
        var winners = from is { } windowStart && to is null
            ? (await PublicLeaderboardCache.GetOrComputeLiveAsync(cache, configuration,
                $"best-results:{(facilityId is { } facility ? facility.ToString("N") : $"all:{visible.Fingerprint}")}:{windowStart.UtcTicks}{starts.Fingerprint}",
                async token => BestResultsSnapshot.From(await WinnersAsync(entries, token)), cancellationToken)).ToDtos()
            : await WinnersAsync(entries, cancellationToken);

        return TypedResults.Ok<IReadOnlyList<BestStatisticsResultDTO>>(winners);
    }

    private static async Task<IReadOnlyList<BestStatisticsResultDTO>> WinnersAsync(IQueryable<StatisticsEntry> entries,
        CancellationToken cancellationToken)
    {
        var winners = await entries.GroupBy(entry => entry.StatisticsItem.Id)
            .Select(group => group.OrderBy(entry => entry.Duration)
                .ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                .Select(entry => new BestStatisticsResultDTO(
                    entry.Id, entry.StatisticsItem.Id, entry.StatisticsItem.Name,
                    entry.StatsProfile!.ProfileName, entry.Facility.Id, entry.Duration, entry.Speed * 3.6))
                .First())
            .ToListAsync(cancellationToken);
        return winners.OrderBy(result => result.StatisticsItemName, StringComparer.Ordinal)
            .ThenBy(result => result.StatisticsItemId).ToList();
    }
}

/// <summary>Cached best results: flat classes, because the module cache serializer cannot read positional records.</summary>
internal sealed class BestResultsSnapshot
{
    public List<BestResultsRow> Rows { get; set; } = [];

    internal static BestResultsSnapshot From(IEnumerable<BestStatisticsResultDTO> results) => new()
    {
        Rows = results.Select(result => new BestResultsRow
        {
            Id = result.Id, StatisticsItemId = result.StatisticsItemId, StatisticsItemName = result.StatisticsItemName,
            ProfileName = result.ProfileName, FacilityId = result.FacilityId, Duration = result.Duration, Speed = result.Speed
        }).ToList()
    };

    internal IReadOnlyList<BestStatisticsResultDTO> ToDtos() => Rows.Select(row => new BestStatisticsResultDTO(
        row.Id, row.StatisticsItemId, row.StatisticsItemName, row.ProfileName, row.FacilityId, row.Duration, row.Speed)).ToList();
}

internal sealed class BestResultsRow
{
    public Guid Id { get; set; }
    public Guid StatisticsItemId { get; set; }
    public string StatisticsItemName { get; set; } = "";
    public string ProfileName { get; set; } = "";
    public Guid FacilityId { get; set; }
    public TimeSpan Duration { get; set; }
    public double Speed { get; set; }
}

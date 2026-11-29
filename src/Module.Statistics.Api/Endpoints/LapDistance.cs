using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Shared lap-count and lap-distance rules for Hall of Fame and the facility lap totals.
/// The default lap item is the single item named <see cref="DefaultItemName"/> until the multi-sport
/// default-lap flag exists. Old writers can still insert unsnapshotted rows between the additive
/// lap-distance migration and cutover, so only a Fixed definition has an authoritative fallback
/// distance; CourseLayout never falls back to its zero sentinel.
/// </summary>
internal static class LapDistance
{
    internal static readonly string DefaultItemName = HallOfFameQuery.ItemName("laps");

    /// <summary>At most two items with the name, so callers can tell missing, single and ambiguous apart.</summary>
    internal static Task<List<StatisticsItem>> FindByNameAsync(StatisticsDbContext storage, string name,
        CancellationToken cancellationToken) =>
        storage.Set<StatisticsItem>().AsNoTracking().Where(item => item.Name == name).Take(2).ToListAsync(cancellationToken);

    /// <summary>A lap count needs a Fixed positive finite distance or the CourseLayout zero sentinel.</summary>
    internal static bool HasCountableDefinition(StatisticsItem item) =>
        item.DistanceMode switch
        {
            StatisticsDistanceMode.Fixed => float.IsFinite(item.Distance) && item.Distance > 0,
            StatisticsDistanceMode.CourseLayout => item.Distance == 0,
            _ => false
        };

    /// <summary>Entries whose distance cannot be counted: a missing snapshot outside Fixed mode, or an invalid snapshot.</summary>
    internal static IQueryable<StatisticsEntry> Uncountable(IQueryable<StatisticsEntry> entries, StatisticsItem item)
    {
        var fixedMode = item.DistanceMode == StatisticsDistanceMode.Fixed;
        return entries.Where(entry =>
            entry.DistanceMetres == null && !fixedMode ||
            entry.DistanceMetres != null && (entry.DistanceMetres <= 0 || entry.DistanceMetres > double.MaxValue));
    }

    /// <summary>
    /// Entries that count. Repeat eligibility in the aggregate: a concurrent bad insert must never
    /// turn the CourseLayout sentinel into a fallback distance.
    /// </summary>
    internal static IQueryable<StatisticsEntry> Countable(IQueryable<StatisticsEntry> entries, StatisticsItem item)
    {
        var fixedMode = item.DistanceMode == StatisticsDistanceMode.Fixed;
        return entries.Where(entry => entry.DistanceMetres == null && fixedMode ||
            entry.DistanceMetres > 0 && entry.DistanceMetres <= double.MaxValue);
    }

    /// <summary>The distance in metres used for a null snapshot; only reached in Fixed mode.</summary>
    internal static double Fallback(StatisticsItem item) => item.Distance;
}

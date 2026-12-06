using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Shared lap-count and lap-distance rules for Hall of Fame and the facility lap totals.
/// The lap item comes from each facility's active layout (<see cref="FacilityLaps"/>). Old writers can still insert unsnapshotted rows between the additive
/// lap-distance migration and cutover, so only a Fixed definition has an authoritative fallback
/// distance; CourseLayout never falls back to its zero sentinel.
/// </summary>
internal static class LapDistance
{
    /// <summary>
    /// The lap items of one facility, or of every facility in <paramref name="facilities"/> when no facility is given.
    /// Throws <see cref="FacilityLapsUnavailableException"/> when Facilities cannot answer.
    /// </summary>
    internal static Task<FacilityLapItems> LapItemsAsync(FacilityLaps laps, Guid? facilityId, FacilityScope facilities,
        CancellationToken cancellationToken) =>
        facilityId is { } facility
            ? laps.ResolveAsync([facility], cancellationToken)
            : laps.ResolveKnownAsync(facilities.Visible, cancellationToken);

    /// <summary>The answer when the facility laps cannot be resolved because Facilities is unavailable.</summary>
    internal static ProblemHttpResult LapsUnavailable() =>
        TypedResults.Problem("Facility layouts could not be read; try again shortly.", statusCode: StatusCodes.Status503ServiceUnavailable);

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

    /// <summary>One public profile's countable laps, their distance in metres, and its uncountable entries.</summary>
    internal sealed record ProfileTotals(Guid UserId, long Count, double Distance, long Uncountable);

    /// <summary>
    /// One pass over the given (already filtered) lap entries, grouped by profile key alone rather than sorted by
    /// name. On PostgreSQL callers only pass short ranges (a window's partial edge hours, or a window shorter than an
    /// hour), read through the time index; longer windows sum <see cref="StatisticsEntryHour"/> rows and all time sums
    /// <see cref="StatisticsEntryTotal"/>. The same pass counts uncountable snapshots, so the snapshot check needs no
    /// second scan. Returns one row per profile; callers rank in memory.
    /// </summary>
    internal static async Task<List<ProfileTotals>> PerProfileAsync(IQueryable<StatisticsEntry> entries, StatisticsItem item,
        CancellationToken cancellationToken)
    {
        var fixedMode = item.DistanceMode == StatisticsDistanceMode.Fixed;
        var distance = Fallback(item);
        var rows = await entries.Where(entry => entry.StatsProfileUserId != null)
            .GroupBy(entry => entry.StatsProfileUserId)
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
        return rows.Select(row => new ProfileTotals(row.UserId!.Value, row.Count, row.Distance, row.Uncountable)).ToList();
    }

    /// <summary>
    /// All-time <see cref="PerProfileAsync"/> without the pass over every lap: on PostgreSQL it sums the trigger-kept
    /// <see cref="StatisticsEntryTotal"/> rows (one per item, profile and facility) of public profiles, at
    /// <paramref name="facilityId"/> when given and within <paramref name="facilities"/>. Elsewhere (SQLite tests,
    /// which have no triggers) it falls back to <paramref name="entries"/>, which must hold the same valid public
    /// entries of the item.
    /// </summary>
    internal static async Task<List<ProfileTotals>> AllTimePerProfileAsync(StatisticsDbContext storage,
        IQueryable<StatisticsEntry> entries, StatisticsItem item, Guid? facilityId, FacilityScope facilities,
        CancellationToken cancellationToken)
    {
        if (!storage.Database.IsNpgsql()) return await PerProfileAsync(entries, item, cancellationToken);

        var fixedMode = item.DistanceMode == StatisticsDistanceMode.Fixed;
        var distance = Fallback(item);
        var itemKey = item.Key;
        var profiles = storage.Set<StatsProfile>();
        var totals = storage.Set<StatisticsEntryTotal>().AsNoTracking().Where(total =>
            total.StatisticsItemKey == itemKey && total.EntryCount > 0 &&
            profiles.Any(profile => profile.UserId == total.StatsProfileUserId && profile.IsPublic))
            .InFacilities(storage, facilityId, facilities, total => total.FacilityKey);
        var rows = await totals.GroupBy(total => total.StatsProfileUserId)
            .Select(group => new
            {
                UserId = group.Key,
                Null = group.Sum(total => total.NullDistanceCount),
                Positive = group.Sum(total => total.PositiveDistanceCount),
                Sum = group.Sum(total => total.PositiveDistanceSum),
                Bad = group.Sum(total => total.BadDistanceCount)
            })
            .ToListAsync(cancellationToken);
        return rows.Select(row => new ProfileTotals(row.UserId,
            row.Positive + (fixedMode ? row.Null : 0),
            (double)row.Sum + (fixedMode ? row.Null * distance : 0),
            row.Bad + (fixedMode ? 0 : row.Null))).ToList();
    }

    /// <summary>
    /// Windowed <see cref="PerProfileAsync"/> on PostgreSQL: sums the trigger-kept <see cref="StatisticsEntryHour"/>
    /// rows of the window's whole hours (public profiles, at <paramref name="facilityId"/> when given, within
    /// <paramref name="facilities"/>) and adds one pass over the partial edge hours of <paramref name="entries"/>,
    /// which must hold the valid public entries of the item in the same scope.
    /// </summary>
    internal static async Task<List<ProfileTotals>> WindowPerProfileAsync(StatisticsDbContext storage, EntryHourWindow window,
        IQueryable<StatisticsEntry> entries, StatisticsItem item, Guid? facilityId, FacilityScope facilities,
        CancellationToken cancellationToken)
    {
        var fixedMode = item.DistanceMode == StatisticsDistanceMode.Fixed;
        var distance = Fallback(item);
        var hours = window.Hours(storage, item.Id, facilityId);
        hours = hours.InFacilities(storage, null, facilities, hour => hour.FacilityKey);
        var rows = await hours.GroupBy(hour => hour.StatsProfileUserId)
            .Select(group => new
            {
                UserId = group.Key,
                Null = group.Sum(hour => hour.NullDistanceCount),
                Positive = group.Sum(hour => hour.PositiveDistanceCount),
                Sum = group.Sum(hour => hour.PositiveDistanceSum),
                Bad = group.Sum(hour => hour.BadDistanceCount)
            })
            .ToListAsync(cancellationToken);
        var edges = await PerProfileAsync(window.Edges(entries), item, cancellationToken);
        return rows.Select(row => new ProfileTotals(row.UserId,
                row.Positive + (fixedMode ? row.Null : 0),
                (double)row.Sum + (fixedMode ? row.Null * distance : 0),
                row.Bad + (fixedMode ? 0 : row.Null)))
            .Concat(edges)
            .GroupBy(row => row.UserId)
            .Select(group => new ProfileTotals(group.Key, group.Sum(row => row.Count), group.Sum(row => row.Distance),
                group.Sum(row => row.Uncountable)))
            .ToList();
    }

    /// <summary>Profile names for the given profile keys, one bounded query.</summary>
    internal static Task<Dictionary<Guid, string>> NamesAsync(StatisticsDbContext storage, IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken) =>
        storage.Set<StatsProfile>().AsNoTracking().Where(profile => ids.Contains(profile.UserId))
            .ToDictionaryAsync(profile => profile.UserId, profile => profile.ProfileName, cancellationToken);

    /// <summary>The distance in metres used for a null snapshot; only reached in Fixed mode.</summary>
    internal static double Fallback(StatisticsItem item) => item.Distance;
}

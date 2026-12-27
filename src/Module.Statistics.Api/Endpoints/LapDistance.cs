using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Shared lap-count and lap-distance rules for Hall of Fame and the facility lap totals.
/// The lap item comes from each facility's active layout (<see cref="FacilityLaps"/>) and always takes its distance
/// from the layout, so a lap counts its recorded distance snapshot: a missing or invalid snapshot is never counted and
/// makes callers report a correction problem (it never falls back to the CourseLayout zero sentinel).
/// </summary>
internal static class LapDistance
{
    /// <summary>
    /// The lap item of one facility, or of every facility in <paramref name="facilities"/> when no facility is given.
    /// Throws <see cref="FacilityLapsUnavailableException"/> when Facilities cannot answer.
    /// </summary>
    internal static Task<StatisticsItem?> LapItemAsync(FacilityLaps laps, Guid? facilityId, FacilityScope facilities,
        CancellationToken cancellationToken) =>
        facilityId is { } facility
            ? laps.ResolveAsync([facility], cancellationToken)
            : laps.ResolveKnownAsync(facilities.Visible, cancellationToken);

    /// <summary>The answer when the facility laps cannot be resolved because Facilities is unavailable.</summary>
    internal static ProblemHttpResult LapsUnavailable() =>
        TypedResults.Problem("Facility layouts could not be read; try again shortly.", statusCode: StatusCodes.Status503ServiceUnavailable);

    /// <summary>One public profile's countable laps, their distance in metres, and its uncountable entries.</summary>
    internal sealed record ProfileTotals(Guid UserId, long Count, double Distance, long Uncountable);

    /// <summary>
    /// One pass over the given (already filtered) lap entries, grouped by profile key alone rather than sorted by
    /// name. On PostgreSQL callers only pass short ranges (a window's partial edge hours, or a window shorter than an
    /// hour), read through the time index; longer windows sum <see cref="StatisticsEntryHour"/> rows and all time sums
    /// <see cref="StatisticsEntryTotal"/>. The same pass counts uncountable snapshots, so the snapshot check needs no
    /// second scan. Returns one row per profile; callers rank in memory.
    /// </summary>
    internal static async Task<List<ProfileTotals>> PerProfileAsync(IQueryable<StatisticsEntry> entries,
        CancellationToken cancellationToken)
    {
        var rows = await entries.Where(entry => entry.StatsProfileUserId != null)
            .GroupBy(entry => entry.StatsProfileUserId)
            .Select(group => new
            {
                UserId = group.Key,
                Count = group.LongCount(entry => entry.DistanceMetres > 0 && entry.DistanceMetres <= double.MaxValue),
                Distance = group.Sum(entry =>
                    entry.DistanceMetres > 0 && entry.DistanceMetres <= double.MaxValue ? entry.DistanceMetres!.Value : 0),
                Uncountable = group.LongCount(entry => entry.DistanceMetres == null ||
                    entry.DistanceMetres <= 0 || entry.DistanceMetres > double.MaxValue)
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
        OfficialStarts official, CancellationToken cancellationToken, RankingFilter? ranking = null)
    {
        if (!storage.Database.IsNpgsql()) return await PerProfileAsync(entries, cancellationToken);

        ranking ??= RankingFilter.Open;
        var itemKey = item.Key;
        var profiles = ranking.Profiles(storage.Set<StatsProfile>());
        if (ranking.Age is not null) return await AgedPerProfileAsync(storage, profiles, item, facilityId, facilities, official, ranking, cancellationToken);
        var totals = storage.Set<StatisticsEntryTotal>().AsNoTracking().Where(total =>
            total.StatisticsItemKey == itemKey && total.EntryCount > 0 &&
            profiles.Any(profile => profile.UserId == total.StatsProfileUserId))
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
        var totalRows = rows.Select(row => new ProfileTotals(row.UserId, row.Positive, (double)row.Sum, row.Bad + row.Null));
        if (official.Starts.Count == 0) return totalRows.ToList();

        // Running totals have no times: give back the rollup hours before each facility's opening (whole hours, since
        // official starts are). Pre-opening history is short, so this reads few rows.
        var preOpening = await official.PreOpening(storage.Set<StatisticsEntryHour>().AsNoTracking().Where(hour =>
                hour.StatisticsItemKey == itemKey && profiles.Any(profile => profile.UserId == hour.StatsProfileUserId))
                .InFacilities(storage, facilityId, facilities, hour => hour.FacilityKey))
            .GroupBy(hour => hour.StatsProfileUserId)
            .Select(group => new
            {
                UserId = group.Key,
                Null = group.Sum(hour => hour.NullDistanceCount),
                Positive = group.Sum(hour => hour.PositiveDistanceCount),
                Sum = group.Sum(hour => hour.PositiveDistanceSum),
                Bad = group.Sum(hour => hour.BadDistanceCount)
            })
            .ToListAsync(cancellationToken);
        return totalRows
            .Concat(preOpening.Select(row => new ProfileTotals(row.UserId, -row.Positive, -(double)row.Sum, -(row.Bad + row.Null))))
            .GroupBy(row => row.UserId)
            .Select(group => new ProfileTotals(group.Key, group.Sum(row => row.Count), group.Sum(row => row.Distance),
                group.Sum(row => row.Uncountable)))
            .ToList();
    }

    /// <summary>
    /// All-time totals in an age group on PostgreSQL: sums the trigger-kept <see cref="StatisticsEntryHour"/> rows of
    /// the ranking's riders whose UTC year puts the rider at a race age inside the group, one row per rider-hour
    /// rather than every lap.
    /// </summary>
    private static async Task<List<ProfileTotals>> AgedPerProfileAsync(StatisticsDbContext storage,
        IQueryable<StatsProfile> profiles, StatisticsItem item, Guid? facilityId, FacilityScope facilities,
        OfficialStarts official, RankingFilter ranking, CancellationToken cancellationToken)
    {
        var (itemKey, min, max) = (item.Key, ranking.MinAge, ranking.MaxAge);
        var hours = official.Official(storage.Set<StatisticsEntryHour>().AsNoTracking()
            .Where(hour => hour.StatisticsItemKey == itemKey)
            .InFacilities(storage, facilityId, facilities, hour => hour.FacilityKey));
        var rows = await (from hour in hours
                          join profile in profiles on hour.StatsProfileUserId equals profile.UserId
                          where hour.HourStart.Year - profile.BirthDate!.Value.Year >= min && hour.HourStart.Year - profile.BirthDate.Value.Year <= max
                          group hour by hour.StatsProfileUserId into grouped
                          select new
                          {
                              UserId = grouped.Key,
                              Null = grouped.Sum(hour => hour.NullDistanceCount),
                              Positive = grouped.Sum(hour => hour.PositiveDistanceCount),
                              Sum = grouped.Sum(hour => hour.PositiveDistanceSum),
                              Bad = grouped.Sum(hour => hour.BadDistanceCount)
                          })
            .ToListAsync(cancellationToken);
        return rows.Select(row => new ProfileTotals(row.UserId, row.Positive, (double)row.Sum, row.Bad + row.Null)).ToList();
    }

    /// <summary>
    /// Windowed <see cref="PerProfileAsync"/> on PostgreSQL: sums the trigger-kept <see cref="StatisticsEntryHour"/>
    /// rows of the window's whole hours (<paramref name="riders"/>, or the public profiles when not given, at
    /// <paramref name="facilityId"/> when given, within <paramref name="facilities"/>) and adds one pass over the
    /// partial edge hours of <paramref name="entries"/>, which must hold the same riders' valid entries of the item in
    /// the same scope.
    /// </summary>
    internal static async Task<List<ProfileTotals>> WindowPerProfileAsync(StatisticsDbContext storage, EntryHourWindow window,
        IQueryable<StatisticsEntry> entries, StatisticsItem item, Guid? facilityId, FacilityScope facilities,
        OfficialStarts official, CancellationToken cancellationToken, IQueryable<StatsProfile>? riders = null)
    {
        var hours = window.Hours(storage, item.Id, facilityId, riders);
        hours = official.Official(hours.InFacilities(storage, null, facilities, hour => hour.FacilityKey));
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
        var edges = await PerProfileAsync(official.Official(window.Edges(entries)), cancellationToken);
        return rows.Select(row => new ProfileTotals(row.UserId, row.Positive, (double)row.Sum, row.Bad + row.Null))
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
}

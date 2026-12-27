using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Splits a UTC window [from, to) into the whole hours read from the trigger-kept
/// <see cref="StatisticsEntryHour"/> rollup and the partial hours at its edges read from the entries, so a season or
/// custom period reads one row per rider-hour instead of every entry. An open end runs to the last hour. Only on
/// PostgreSQL (the rollup needs its triggers); a window shorter than a whole hour reads only entries.
/// </summary>
internal sealed record EntryHourWindow(DateTime From, DateTime? To, DateTime HourFrom, DateTime? HourTo)
{
    internal static EntryHourWindow? For(StatisticsDbContext storage, DateTimeOffset from, DateTimeOffset? to)
    {
        if (!storage.Database.IsNpgsql()) return null;
        var start = from.UtcDateTime;
        var end = to?.UtcDateTime;
        var hourFrom = Floor(start) == start ? start : Floor(start).AddHours(1);
        DateTime? hourTo = end is { } e ? Floor(e) : null;
        if (hourTo is { } h && h <= hourFrom) return null;
        return new EntryHourWindow(start, end, hourFrom, hourTo);
    }

    private static DateTime Floor(DateTime utc) =>
        new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerHour, DateTimeKind.Utc);

    /// <summary>The rollup's whole hours of the item, at <paramref name="facilityId"/> when given, for
    /// <paramref name="riders"/> (the public profiles when not given).</summary>
    internal IQueryable<StatisticsEntryHour> Hours(StatisticsDbContext storage, Guid itemId, Guid? facilityId,
        IQueryable<StatsProfile>? riders = null)
    {
        var profiles = riders ?? storage.Set<StatsProfile>().Where(profile => profile.IsPublic);
        var hourFrom = HourFrom;
        var itemKey = storage.Set<StatisticsItem>().Where(item => item.Id == itemId).Select(item => item.Key);
        var hours = storage.Set<StatisticsEntryHour>().AsNoTracking()
            .Where(hour => hour.StatisticsItemKey == itemKey.First() && hour.HourStart >= hourFrom &&
                profiles.Any(profile => profile.UserId == hour.StatsProfileUserId))
            .InFacilities(storage, facilityId, FacilityScope.All, hour => hour.FacilityKey);
        if (HourTo is { } hourTo) hours = hours.Where(hour => hour.HourStart < hourTo);
        return hours;
    }

    /// <summary>The given entries restricted to the partial hours before <see cref="HourFrom"/> and from <see cref="HourTo"/>.</summary>
    internal IQueryable<StatisticsEntry> Edges(IQueryable<StatisticsEntry> entries)
    {
        var (from, hourFrom) = (From, HourFrom);
        if (HourTo is { } hourTo && To is { } to)
            return entries.Where(entry => entry.TimeEnd >= from && entry.TimeEnd < hourFrom ||
                entry.TimeEnd >= hourTo && entry.TimeEnd < to);
        return entries.Where(entry => entry.TimeEnd >= from && entry.TimeEnd < hourFrom);
    }
}

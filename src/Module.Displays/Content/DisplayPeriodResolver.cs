using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.Module.Displays.Content;

/// <summary>
/// Resolves a panel period to UTC bounds <c>[from, to)</c> at request time, in the display's time zone. Calendar
/// boundaries are local midnights: today, ISO week (Monday), month, season and lastNDays (today and the N-1 days
/// before it, so N=1 equals today). A season runs from the first day of its start month to the end of its end month;
/// when the start month is after the end month (September to March) it spans the year end. "Season" is the latest
/// season that has started (so between March and September it is the season that just ended), "previous season" the
/// one before it. A local midnight that falls in a DST gap moves to the first valid local time after it; an ambiguous
/// one takes the earlier instant.
/// </summary>
public static class DisplayPeriodResolver
{
    public static DisplayResolvedPeriodDTO Resolve(DisplayPeriodDTO period, TimeZoneInfo zone, int seasonStartMonth,
        int seasonEndMonth, TimeProvider clock) =>
        Resolve(period, zone, seasonStartMonth, seasonEndMonth, clock.GetUtcNow());

    public static DisplayResolvedPeriodDTO Resolve(DisplayPeriodDTO period, TimeZoneInfo zone, int seasonStartMonth,
        int seasonEndMonth, DateTimeOffset now)
    {
        if (seasonStartMonth is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(seasonStartMonth));
        if (seasonEndMonth is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(seasonEndMonth));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        DateTimeOffset Start(DateOnly day) => StartOfDay(day, zone);

        switch (period.Kind)
        {
            case DisplayPeriodKind.Today:
                return new(period.Kind, Start(today), Start(today.AddDays(1)));
            case DisplayPeriodKind.ThisWeek:
            {
                var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
                return new(period.Kind, Start(monday), Start(monday.AddDays(7)));
            }
            case DisplayPeriodKind.ThisMonth:
            {
                var first = new DateOnly(today.Year, today.Month, 1);
                return new(period.Kind, Start(first), Start(first.AddMonths(1)));
            }
            case DisplayPeriodKind.Season or DisplayPeriodKind.PreviousSeason:
            {
                var startYear = today.Month >= seasonStartMonth ? today.Year : today.Year - 1;
                if (period.Kind == DisplayPeriodKind.PreviousSeason) startYear--;
                var first = new DateOnly(startYear, seasonStartMonth, 1);
                var spansYearEnd = seasonStartMonth > seasonEndMonth;
                var endYear = spansYearEnd ? startYear + 1 : startYear;
                var end = new DateOnly(endYear, seasonEndMonth, 1).AddMonths(1);
                return new(period.Kind, Start(first), Start(end), SeasonStartYear: startYear, SeasonEndYear: endYear);
            }
            case DisplayPeriodKind.AllTime:
                return new(period.Kind, null, null);
            case DisplayPeriodKind.LastNDays:
            {
                var days = period.Days ?? throw new ArgumentException("lastNDays needs days.", nameof(period));
                if (days < 1) throw new ArgumentException("lastNDays needs at least one day.", nameof(period));
                return new(period.Kind, Start(today.AddDays(1 - days)), Start(today.AddDays(1)), Days: days);
            }
            case DisplayPeriodKind.FixedWindow:
            {
                var from = period.FromUtc ?? throw new ArgumentException("fixedWindow needs fromUtc.", nameof(period));
                var to = period.ToUtc ?? throw new ArgumentException("fixedWindow needs toUtc.", nameof(period));
                return new(period.Kind, from.ToUniversalTime(), to.ToUniversalTime());
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(period), period.Kind, "Unknown period kind.");
        }
    }

    /// <summary>The first instant of a local calendar day, in UTC.</summary>
    public static DateTimeOffset StartOfDay(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // A gap at midnight (for example a spring-forward at 00:00): the day starts at the first valid local time.
        var guard = 0;
        while (zone.IsInvalidTime(local) && guard++ < 24 * 60) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}

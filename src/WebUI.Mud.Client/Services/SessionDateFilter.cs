using System.Globalization;
using MudBlazor;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The day range filter on the session list. Days are whole calendar days in the viewer's display zone, both ends
/// inclusive; either end may be open. The address keeps them as <c>?from=yyyy-MM-dd&amp;to=yyyy-MM-dd</c>.
/// </summary>
public static class SessionDateFilter
{
    private const string QueryFormat = "yyyy-MM-dd";

    /// <summary>The range in the address, or null when neither end parses.</summary>
    public static DateRange? Parse(string? from, string? to) => Normalize(new DateRange(Day(from), Day(to)));

    /// <summary>Drops a range without ends and swaps reversed ends.</summary>
    public static DateRange? Normalize(DateRange? range)
    {
        var start = range?.Start?.Date;
        var end = range?.End?.Date;
        if (start is null && end is null) return null;
        if (start > end) (start, end) = (end, start);
        return new DateRange(start, end);
    }

    /// <summary>True when both ranges cover the same days (or both are unset).</summary>
    public static bool Same(DateRange? a, DateRange? b) => a?.Start?.Date == b?.Start?.Date && a?.End?.Date == b?.End?.Date;

    public static string? Format(DateTime? day) => day?.ToString(QueryFormat, CultureInfo.InvariantCulture);

    /// <summary>The list page address with the range in its query.</summary>
    public static string WithDates(string page, DateRange? range)
    {
        var query = new List<string>();
        if (Format(range?.Start) is { } from) query.Add($"from={from}");
        if (Format(range?.End) is { } to) query.Add($"to={to}");
        return query.Count == 0 ? page : $"{page}?{string.Join('&', query)}";
    }

    /// <summary>
    /// The UTC instants the Statistics list filters on: from the start of the first day to the start of the day after
    /// the last. A session counts when it overlaps the range.
    /// </summary>
    public static (DateTimeOffset? From, DateTimeOffset? To) Instants(DateRange? range, TimeZoneInfo zone)
    {
        return (range?.Start is { } start ? StartOfDay(start, zone) : null, range?.End is { } end ? StartOfDay(end.AddDays(1), zone) : null);
    }

    /// <summary>The instants in the viewer's display zone; callers wait for <see cref="EffectiveDisplaySettings.IsReady"/>.</summary>
    public static (DateTimeOffset? From, DateTimeOffset? To) Instants(DateRange? range, EffectiveDisplaySettings display) =>
        range is null ? (null, null) : Instants(range, display.Zone ?? throw new InvalidOperationException("The display time zone is not known yet."));

    /// <summary>The removable filter chip text, or null without a range.</summary>
    public static string? Label(DateRange? range, CultureInfo culture, string fromFormat, string untilFormat)
    {
        string Day(DateTime value) => value.ToString(culture.DateTimeFormat.ShortDatePattern, culture);
        return (range?.Start, range?.End) switch
        {
            ({ } start, { } end) when start.Date == end.Date => Day(start),
            ({ } start, { } end) => $"{Day(start)} – {Day(end)}",
            ({ } start, null) => string.Format(culture, fromFormat, Day(start)),
            (null, { } end) => string.Format(culture, untilFormat, Day(end)),
            _ => null
        };
    }

    /// <summary>Local midnight, or the first valid minute after it when the clocks skip midnight; the earlier instant when it repeats.</summary>
    internal static DateTimeOffset StartOfDay(DateTime day, TimeZoneInfo zone)
    {
        var wall = DateTime.SpecifyKind(day.Date, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(wall)) wall = wall.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset).ToUniversalTime();
    }

    private static DateTime? Day(string? value) =>
        DateTime.TryParseExact(value, QueryFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}

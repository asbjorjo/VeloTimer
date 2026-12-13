namespace VeloTime.Platform.Test;

/// <summary>
/// Days on which midnight is skipped or repeated in a zone that changes its clocks at midnight, read from the
/// installed time zone data instead of hard-coded. Future rules change with tzdata releases (a runner image
/// update once broke tests pinned to 2026 dates), so only past years are searched, newest first.
/// </summary>
internal static class MidnightTransitions
{
    public const string Zone = "America/Havana";

    public static (DateOnly Gap, DateOnly Repeated) Find()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(Zone);
        for (var year = 2025; year >= 2010; year--)
        {
            DateOnly? gap = null, repeated = null;
            for (var day = new DateOnly(year, 1, 1); day.Year == year; day = day.AddDays(1))
            {
                var midnight = day.ToDateTime(TimeOnly.MinValue);
                if (zone.IsInvalidTime(midnight)) gap ??= day;
                else if (zone.IsAmbiguousTime(midnight)) repeated ??= day;
            }
            if (gap is { } g && repeated is { } r) return (g, r);
        }
        throw new InvalidOperationException($"No year with both a skipped and a repeated midnight in {Zone}.");
    }
}

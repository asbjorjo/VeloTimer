using VeloTime.Module.Displays.Content;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.Module.Displays.Api.Test;

public sealed class DisplayPeriodResolverTests
{
    private static readonly TimeZoneInfo Oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");

    private static DateTimeOffset Utc(string text) => DateTimeOffset.Parse(text).ToUniversalTime();

    private static DisplayResolvedPeriodDTO Resolve(DisplayPeriodKind kind, string now, int start = 9, int end = 3,
        TimeZoneInfo? zone = null, int? days = null) =>
        DisplayPeriodResolver.Resolve(new DisplayPeriodDTO(kind, days), zone ?? Oslo, start, end, new TestClock(Utc(now)));

    private static void Bounds(DisplayResolvedPeriodDTO period, string? from, string? to)
    {
        Assert.Equal(from is null ? null : Utc(from), period.FromUtc);
        Assert.Equal(to is null ? null : Utc(to), period.ToUtc);
        Assert.All(new[] { period.FromUtc, period.ToUtc }, b => Assert.True(b is null || b.Value.Offset == TimeSpan.Zero));
    }

    [Theory]
    [InlineData("2026-11-29T10:00:00Z", "2026-11-28T23:00:00Z", "2026-11-29T23:00:00Z")]
    // 23:30 UTC is already the next local day.
    [InlineData("2026-11-29T23:30:00Z", "2026-11-29T23:00:00Z", "2026-11-30T23:00:00Z")]
    [InlineData("2026-11-29T22:59:59Z", "2026-11-28T23:00:00Z", "2026-11-29T23:00:00Z")]
    // Spring forward: a 23-hour local day.
    [InlineData("2026-03-29T12:00:00Z", "2026-03-28T23:00:00Z", "2026-03-29T22:00:00Z")]
    // Fall back: a 25-hour local day.
    [InlineData("2026-10-25T12:00:00Z", "2026-10-24T22:00:00Z", "2026-10-25T23:00:00Z")]
    // Summer time.
    [InlineData("2026-07-01T21:59:00Z", "2026-06-30T22:00:00Z", "2026-07-01T22:00:00Z")]
    public void TodayIsTheLocalCalendarDay(string now, string from, string to) =>
        Bounds(Resolve(DisplayPeriodKind.Today, now), from, to);

    [Theory]
    // Sunday 29 November: the ISO week started on Monday 23 November.
    [InlineData("2026-11-29T22:00:00Z", "2026-11-22T23:00:00Z", "2026-11-29T23:00:00Z")]
    // Monday 30 November 00:30 local starts a new week.
    [InlineData("2026-11-29T23:30:00Z", "2026-11-29T23:00:00Z", "2026-12-06T23:00:00Z")]
    // The week of the fall-back change has 169 hours.
    [InlineData("2026-10-21T12:00:00Z", "2026-10-18T22:00:00Z", "2026-10-25T23:00:00Z")]
    // A week across the year end.
    [InlineData("2027-01-01T12:00:00Z", "2026-12-27T23:00:00Z", "2027-01-03T23:00:00Z")]
    public void ThisWeekStartsOnMonday(string now, string from, string to) =>
        Bounds(Resolve(DisplayPeriodKind.ThisWeek, now), from, to);

    [Theory]
    [InlineData("2026-11-29T10:00:00Z", "2026-10-31T23:00:00Z", "2026-11-30T23:00:00Z")]
    // October holds the fall-back change: from summer to winter offset.
    [InlineData("2026-10-15T10:00:00Z", "2026-09-30T22:00:00Z", "2026-10-31T23:00:00Z")]
    // 31 December 23:30 local is still December; 1 January 00:30 local is January.
    [InlineData("2026-12-31T22:30:00Z", "2026-11-30T23:00:00Z", "2026-12-31T23:00:00Z")]
    [InlineData("2026-12-31T23:30:00Z", "2026-12-31T23:00:00Z", "2027-01-31T23:00:00Z")]
    public void ThisMonthIsTheLocalCalendarMonth(string now, string from, string to) =>
        Bounds(Resolve(DisplayPeriodKind.ThisMonth, now), from, to);

    [Theory]
    [InlineData("2026-11-29T10:00:00Z", 2026, 2027, "2026-08-31T22:00:00Z", "2027-03-31T22:00:00Z")]
    [InlineData("2027-02-10T10:00:00Z", 2026, 2027, "2026-08-31T22:00:00Z", "2027-03-31T22:00:00Z")]
    // Between seasons the latest season that started is shown (the one that just ended).
    [InlineData("2026-06-15T10:00:00Z", 2025, 2026, "2025-08-31T22:00:00Z", "2026-03-31T22:00:00Z")]
    // Rollover at local midnight on 1 September.
    [InlineData("2026-08-31T21:59:59Z", 2025, 2026, "2025-08-31T22:00:00Z", "2026-03-31T22:00:00Z")]
    [InlineData("2026-08-31T22:00:00Z", 2026, 2027, "2026-08-31T22:00:00Z", "2027-03-31T22:00:00Z")]
    // The last local second of March is still the season.
    [InlineData("2027-03-31T21:59:59Z", 2026, 2027, "2026-08-31T22:00:00Z", "2027-03-31T22:00:00Z")]
    public void SeasonSpansTheYearEnd(string now, int startYear, int endYear, string from, string to)
    {
        var season = Resolve(DisplayPeriodKind.Season, now);
        Bounds(season, from, to);
        Assert.Equal((startYear, endYear), (season.SeasonStartYear, season.SeasonEndYear));
    }

    [Theory]
    [InlineData("2026-11-29T10:00:00Z", 2025, 2026, "2025-08-31T22:00:00Z", "2026-03-31T22:00:00Z")]
    [InlineData("2026-06-15T10:00:00Z", 2024, 2025, "2024-08-31T22:00:00Z", "2025-03-31T22:00:00Z")]
    [InlineData("2026-08-31T22:00:00Z", 2025, 2026, "2025-08-31T22:00:00Z", "2026-03-31T22:00:00Z")]
    public void PreviousSeasonIsTheOneBefore(string now, int startYear, int endYear, string from, string to)
    {
        var season = Resolve(DisplayPeriodKind.PreviousSeason, now);
        Bounds(season, from, to);
        Assert.Equal((startYear, endYear), (season.SeasonStartYear, season.SeasonEndYear));
    }

    [Fact]
    public void SeasonWithinOneYearAndFullYearSeasons()
    {
        var summer = Resolve(DisplayPeriodKind.Season, "2026-11-29T10:00:00Z", start: 4, end: 9);
        Bounds(summer, "2026-03-31T22:00:00Z", "2026-09-30T22:00:00Z");
        Assert.Equal((2026, 2026), (summer.SeasonStartYear, summer.SeasonEndYear));
        var early = Resolve(DisplayPeriodKind.Season, "2026-02-01T10:00:00Z", start: 4, end: 9);
        Assert.Equal((2025, 2025), (early.SeasonStartYear, early.SeasonEndYear));

        var calendar = Resolve(DisplayPeriodKind.Season, "2026-11-29T10:00:00Z", start: 1, end: 12);
        Bounds(calendar, "2025-12-31T23:00:00Z", "2026-12-31T23:00:00Z");
        Assert.Equal((2026, 2026), (calendar.SeasonStartYear, calendar.SeasonEndYear));

        var fullYear = Resolve(DisplayPeriodKind.Season, "2026-11-29T10:00:00Z", start: 9, end: 8);
        Bounds(fullYear, "2026-08-31T22:00:00Z", "2027-08-31T22:00:00Z");

        var oneMonth = Resolve(DisplayPeriodKind.PreviousSeason, "2026-11-29T10:00:00Z", start: 12, end: 12);
        Bounds(oneMonth, "2024-11-30T23:00:00Z", "2024-12-31T23:00:00Z");
    }

    [Theory]
    [InlineData(1, "2026-11-28T23:00:00Z")]
    [InlineData(7, "2026-11-22T23:00:00Z")]
    // Crosses the fall-back change: starts at a summer-time midnight.
    [InlineData(60, "2026-09-30T22:00:00Z")]
    public void LastNDaysAreWholeLocalDaysEndingTonight(int days, string from)
    {
        var period = Resolve(DisplayPeriodKind.LastNDays, "2026-11-29T10:00:00Z", days: days);
        Bounds(period, from, "2026-11-29T23:00:00Z");
        Assert.Equal(days, period.Days);
        Assert.Null(period.SeasonStartYear);
    }

    [Fact]
    public void LastOneDayEqualsToday() => Assert.Equal(
        Resolve(DisplayPeriodKind.Today, "2026-03-29T12:00:00Z") with { Kind = DisplayPeriodKind.LastNDays, Days = 1 },
        Resolve(DisplayPeriodKind.LastNDays, "2026-03-29T12:00:00Z", days: 1));

    [Fact]
    public void FixedWindowAndAllTime()
    {
        var window = DisplayPeriodResolver.Resolve(new DisplayPeriodDTO(DisplayPeriodKind.FixedWindow,
                FromUtc: DateTimeOffset.Parse("2025-12-24T00:00:00+01:00"), ToUtc: DateTimeOffset.Parse("2026-01-01T00:00:00+01:00")),
            Oslo, 9, 3, new TestClock(Utc("2026-11-29T10:00:00Z")));
        Bounds(window, "2025-12-23T23:00:00Z", "2025-12-31T23:00:00Z");
        Bounds(Resolve(DisplayPeriodKind.AllTime, "2026-11-29T10:00:00Z"), null, null);
    }

    [Fact]
    public void ResolutionUsesTheDisplayTimeZone()
    {
        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        Bounds(Resolve(DisplayPeriodKind.Today, "2026-11-29T03:00:00Z", zone: newYork), "2026-11-28T05:00:00Z", "2026-11-29T05:00:00Z");
        Bounds(Resolve(DisplayPeriodKind.Today, "2026-11-29T03:00:00Z", zone: TimeZoneInfo.Utc), "2026-11-29T00:00:00Z", "2026-11-30T00:00:00Z");
    }

    [Fact]
    public void MidnightInADstGapStartsAtTheFirstValidLocalTime()
    {
        // Chile springs forward at local midnight on the first Sunday of September.
        var santiago = TimeZoneInfo.FindSystemTimeZoneById("America/Santiago");
        var midnight = new DateTime(2026, 9, 6, 0, 0, 0, DateTimeKind.Unspecified);
        Assert.True(santiago.IsInvalidTime(midnight));
        var today = Resolve(DisplayPeriodKind.Today, "2026-09-06T15:00:00Z", zone: santiago);
        Assert.Equal(new DateTime(2026, 9, 6, 1, 0, 0), TimeZoneInfo.ConvertTime(today.FromUtc!.Value, santiago).DateTime);
        Assert.Equal(TimeSpan.FromHours(23), today.ToUtc - today.FromUtc);
    }

    [Fact]
    public void CustomZoneGapAndAmbiguousMidnight()
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 3, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 1, 0, 0), 10, 1));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test/Midnight", TimeSpan.Zero, "Midnight", "Midnight", "Midnight DST", [rule]);
        Assert.True(zone.IsInvalidTime(new DateTime(2026, 3, 1)));
        Assert.True(zone.IsAmbiguousTime(new DateTime(2026, 10, 1)));

        // 1 March: the day starts at 01:00 local (+01:00), 23 hours long.
        Bounds(Resolve(DisplayPeriodKind.Today, "2026-03-01T12:00:00Z", zone: zone), "2026-03-01T00:00:00Z", "2026-03-01T23:00:00Z");
        // 1 October: the earlier of the two local midnights (+01:00), 25 hours long.
        Bounds(Resolve(DisplayPeriodKind.Today, "2026-10-01T12:00:00Z", zone: zone), "2026-09-30T23:00:00Z", "2026-10-02T00:00:00Z");
    }

    [Fact]
    public void ResolvedNowComesFromTheTimeProvider()
    {
        var clock = new TestClock(Utc("2026-11-29T10:00:00Z"));
        var period = new DisplayPeriodDTO(DisplayPeriodKind.Today);
        var first = DisplayPeriodResolver.Resolve(period, Oslo, 9, 3, clock);
        clock.Now = Utc("2026-11-30T10:00:00Z");
        Assert.Equal(first.ToUtc, DisplayPeriodResolver.Resolve(period, Oslo, 9, 3, clock).FromUtc);
    }

    [Fact]
    public void ActivityLimitMatchesStatistics() => Assert.Equal(TimeSpan.FromDays(31), DisplayLimits.MaximumActivityPeriod);
}

using System.Globalization;
using MudBlazor;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

public sealed class SessionDateFilterTests
{
    private static readonly TimeZoneInfo Oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");

    [Fact]
    public void Parse_ReadsIsoDaysAndSwapsReversedEnds()
    {
        var range = SessionDateFilter.Parse("2026-12-18", "2026-12-01")!;
        Assert.Equal(new DateTime(2026, 12, 1), range.Start);
        Assert.Equal(new DateTime(2026, 12, 18), range.End);
        Assert.Null(SessionDateFilter.Parse(null, "garbage"));
        Assert.Equal(new DateRange(new DateTime(2026, 12, 1), null), SessionDateFilter.Parse("2026-12-01", null));
    }

    [Fact]
    public void Instants_CoverWholeLocalDaysWithTheLastDayIncluded()
    {
        var (from, to) = SessionDateFilter.Instants(new DateRange(new DateTime(2026, 12, 1), new DateTime(2026, 12, 18)), Oslo);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 23, 0, 0, TimeSpan.Zero), from);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 23, 0, 0, TimeSpan.Zero), to);

        // Summer time: midnight is 22:00 UTC; an open end stays open.
        var (summer, open) = SessionDateFilter.Instants(new DateRange(new DateTime(2026, 7, 1), null), Oslo);
        Assert.Equal(new DateTimeOffset(2026, 6, 30, 22, 0, 0, TimeSpan.Zero), summer);
        Assert.Null(open);
        Assert.Equal((null, null), SessionDateFilter.Instants(null, Oslo));
    }

    [Fact]
    public void Same_ComparesDaysAndTreatsTwoUnsetRangesAlike()
    {
        Assert.True(SessionDateFilter.Same(null, null));
        Assert.True(SessionDateFilter.Same(SessionDateFilter.Parse("2026-12-01", null), new DateRange(new DateTime(2026, 12, 1, 13, 0, 0), null)));
        Assert.False(SessionDateFilter.Same(SessionDateFilter.Parse("2026-12-01", null), null));
        Assert.False(SessionDateFilter.Same(SessionDateFilter.Parse("2026-12-01", "2026-12-02"), SessionDateFilter.Parse("2026-12-01", null)));
    }

    [Fact]
    public void WithDates_KeepsTheRangeInTheAddress()
    {
        var range = new DateRange(new DateTime(2026, 12, 1), new DateTime(2026, 12, 18));
        Assert.Equal("/me/sessions?from=2026-12-01&to=2026-12-18", SessionDateFilter.WithDates("/me/sessions", range));
        Assert.Equal("/me/sessions?to=2026-12-18", SessionDateFilter.WithDates("/me/sessions", new DateRange(null, new DateTime(2026, 12, 18))));
        Assert.Equal("/me/sessions", SessionDateFilter.WithDates("/me/sessions", null));
    }

    [Fact]
    public void Label_NamesOneDayARangeOrAnOpenEnd()
    {
        var culture = CultureInfo.GetCultureInfo("nb-NO");
        Assert.Equal("01.12.2026 – 18.12.2026",
            SessionDateFilter.Label(new DateRange(new DateTime(2026, 12, 1), new DateTime(2026, 12, 18)), culture, "Fra {0}", "Til og med {0}"));
        Assert.Equal("01.12.2026", SessionDateFilter.Label(new DateRange(new DateTime(2026, 12, 1), new DateTime(2026, 12, 1)), culture, "Fra {0}", "Til {0}"));
        Assert.Equal("Fra 01.12.2026", SessionDateFilter.Label(new DateRange(new DateTime(2026, 12, 1), null), culture, "Fra {0}", "Til {0}"));
        Assert.Equal("Til 18.12.2026", SessionDateFilter.Label(new DateRange(null, new DateTime(2026, 12, 18)), culture, "Fra {0}", "Til {0}"));
        Assert.Null(SessionDateFilter.Label(null, culture, "Fra {0}", "Til {0}"));
    }
}

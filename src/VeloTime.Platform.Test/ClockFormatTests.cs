using System.Globalization;
using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

public sealed class ClockFormatTests
{
    [Theory]
    [InlineData("h:mm tt", false, "HH:mm")]
    [InlineData("h:mm:ss tt", false, "HH:mm:ss")]
    [InlineData("h:mm tt", false, "HH:mm")]
    [InlineData("tt h:mm", false, "HH:mm")]
    [InlineData("tth:mm", false, "HH:mm")]
    [InlineData("HH:mm", false, "HH:mm")]
    [InlineData("H.mm", false, "H.mm")]
    [InlineData("HH:mm", true, "h:mm tt")]
    [InlineData("HH:mm:ss", true, "h:mm:ss tt")]
    [InlineData("H.mm", true, "h.mm tt")]
    [InlineData("h:mm tt", true, "h:mm tt")]
    [InlineData("HH'h'mm", true, "h'h'mm tt")]
    [InlineData("h'h'mm tt", false, "HH'h'mm")]
    public void Rewrite_ChangesOnlyHourSpecifiersAndDesignator(string pattern, bool twelveHour, string expected) =>
        Assert.Equal(expected, ClockFormat.Rewrite(pattern, twelveHour));

    [Fact]
    public void Null_KeepsTheCultureItself()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        Assert.Same(culture, ClockFormat.WithHourCycle(culture, null));
    }

    [Theory]
    [InlineData("en-US", "h23", "15:30", "15:30:45")]
    [InlineData("en", "h23", "15:30", "15:30:45")]
    [InlineData("nb-NO", "h23", "15:30", "15:30:45")]
    [InlineData("nb-NO", "h12", "3:30 ", "3:30:45 ")]
    [InlineData("en-GB", "h12", "3:30 ", "3:30:45 ")]
    [InlineData("en-US", "h12", "3:30", "3:30:45")]
    public void WithHourCycle_FormatsShortAndLongTimesInTheChosenClock(string name, string hourCycle, string shortPrefix, string longPrefix)
    {
        var culture = ClockFormat.WithHourCycle(CultureInfo.GetCultureInfo(name), hourCycle);
        var afternoon = new DateTime(2026, 11, 30, 15, 30, 45);
        Assert.StartsWith(shortPrefix, afternoon.ToString("t", culture));
        Assert.StartsWith(longPrefix, afternoon.ToString("T", culture));
        Assert.True(culture.IsReadOnly);
        if (hourCycle == "h12")
            Assert.EndsWith(culture.DateTimeFormat.PMDesignator, afternoon.ToString("t", culture));
        else
            Assert.DoesNotContain(CultureInfo.GetCultureInfo("en-US").DateTimeFormat.PMDesignator, afternoon.ToString("T", culture));
        // Dates are untouched: only the clock changes.
        Assert.Equal(afternoon.ToString("d", CultureInfo.GetCultureInfo(name)), afternoon.ToString("d", culture));
        Assert.StartsWith(afternoon.ToString("d", CultureInfo.GetCultureInfo(name)), afternoon.ToString("G", culture));
        Assert.EndsWith(afternoon.ToString("T", culture), afternoon.ToString("G", culture));
        Assert.EndsWith(afternoon.ToString("t", culture), afternoon.ToString("g", culture));
    }

    [Theory]
    [InlineData(null, "en", null, "3:30")]
    [InlineData(null, "nb-NO", null, "15:30")]
    [InlineData(null, "en", "h23", "15:30")]
    [InlineData(null, "nb-NO", "h12", "3:30")]
    [InlineData("nb-NO", "en", "h12", "3:30")]
    [InlineData("en", "nb-NO", "h23", "15:30")]
    [InlineData("browser", "en", "h23", "15:30")]
    public void EffectiveSettings_ApplyHourCycleRegardlessOfLanguageAndDateCulture(string? dateCulture, string ui, string? hourCycle, string expected)
    {
        var settings = EffectiveDisplaySettings.Create(new DisplayPreferenceDTO("m", "km/h", "utc", null, dateCulture, HourCycle: hourCycle),
            "Europe/Oslo", "en-US", CultureInfo.GetCultureInfo(ui));
        var instant = new DateTimeOffset(2026, 11, 30, 15, 30, 0, TimeSpan.Zero);
        Assert.StartsWith(expected, settings.Local(instant).ToString("t", settings.DateTimeCulture));
        Assert.Contains(expected, settings.ShortTimestamp(instant));
        Assert.Contains(expected, settings.Timestamp(instant));
        Assert.Equal(dateCulture switch { null => ui, "browser" => "en-US", _ => dateCulture }, settings.DateTimeCulture.Name);
    }

    [Fact]
    public void EffectiveSettings_RejectUnknownHourCycle() =>
        Assert.Throws<PresentationValidationException>(() => EffectiveDisplaySettings.Create(
            new DisplayPreferenceDTO("m", "km/h", "utc", null, HourCycle: "h24"), "Europe/Oslo", "en-US", CultureInfo.GetCultureInfo("en")));

    [Theory]
    [InlineData("en-US", "yyyy-MM-dd", "2026-03-07")]
    [InlineData("nb-NO", "yyyy-MM-dd", "2026-03-07")]
    [InlineData("en-US", "dd.MM.yyyy", "07.03.2026")]
    [InlineData("nb-NO", "dd/MM/yyyy", "07/03/2026")]
    [InlineData("nb-NO", "MM/dd/yyyy", "03/07/2026")]
    [InlineData("de-DE", "dd/MM/yyyy", "07/03/2026")]
    public void WithDateFormat_ChangesShortDatesOnly(string name, string dateFormat, string expected)
    {
        var original = CultureInfo.GetCultureInfo(name);
        var culture = ClockFormat.WithDateFormat(original, dateFormat);
        var instant = new DateTime(2026, 3, 7, 15, 30, 45);
        Assert.Equal(expected, instant.ToString("d", culture));
        Assert.Equal(instant.ToString("D", original), instant.ToString("D", culture));
        Assert.Equal(instant.ToString("T", original), instant.ToString("T", culture));
        Assert.Equal($"{expected} {instant.ToString("T", original)}", instant.ToString("G", culture));
        Assert.Equal(instant.Date, DateTime.ParseExact(expected, culture.DateTimeFormat.ShortDatePattern, culture));
        Assert.True(culture.IsReadOnly);
        Assert.Same(original, ClockFormat.WithDateFormat(original, null));
    }

    [Theory]
    [InlineData(null, "nb-NO", null, null, "07.03.2026 15:30")]
    [InlineData(null, "en", null, null, "3/7/2026 3:30")]
    [InlineData(null, "en", "yyyy-MM-dd", "h23", "2026-03-07 15:30")]
    [InlineData("nb-NO", "en", "MM/dd/yyyy", "h12", "03/07/2026 3:30")]
    [InlineData("en", "nb-NO", "dd.MM.yyyy", null, "07.03.2026 3:30")]
    public void EffectiveSettings_ApplyDateFormatAndClockTogether(string? dateCulture, string ui, string? dateFormat, string? hourCycle, string expected)
    {
        var settings = EffectiveDisplaySettings.Create(
            new DisplayPreferenceDTO("m", "km/h", "utc", null, dateCulture, HourCycle: hourCycle, DateFormat: dateFormat),
            "Europe/Oslo", "en-US", CultureInfo.GetCultureInfo(ui));
        Assert.StartsWith(expected, settings.ShortTimestamp(new DateTimeOffset(2026, 3, 7, 15, 30, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void EffectiveSettings_RejectUnknownDateFormat() =>
        Assert.Throws<PresentationValidationException>(() => EffectiveDisplaySettings.Create(
            new DisplayPreferenceDTO("m", "km/h", "utc", null, DateFormat: "d/M/yyyy"), "Europe/Oslo", "en-US", CultureInfo.GetCultureInfo("en")));
}

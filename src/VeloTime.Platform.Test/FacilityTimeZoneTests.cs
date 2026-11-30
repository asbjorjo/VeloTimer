using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Facilities.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>Facility time zones (issue #206): validation, local midnights and the info screen default.</summary>
public sealed class FacilityTimeZoneTests
{
    [Theory]
    [InlineData("Europe/Oslo", true)]
    [InlineData("America/New_York", true)]
    [InlineData("UTC", true)]
    [InlineData("Etc/UTC", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Oslo", false)]
    [InlineData("W. Europe Standard Time", false)]
    [InlineData("Not/AZone", false)]
    [InlineData(" Europe/Oslo", false)]
    public void IsValid_AcceptsOnlyIanaIds(string? id, bool valid) => Assert.Equal(valid, FacilityTimeZone.IsValid(id));

    [Fact]
    public void ZoneList_ContainsTheDefaultAndOnlyValidIds()
    {
        Assert.Contains(FacilityTimeZone.Default, IanaTimeZones.All);
        Assert.All(IanaTimeZones.All, zone => Assert.True(FacilityTimeZone.IsValid(zone), zone));
    }

    [Fact]
    public async Task Search_MatchesSpacesAsUnderscores() =>
        Assert.Contains("America/New_York", await IanaTimeZones.Search("new york"));

    [Theory]
    // Ordinary days: local midnight, whatever the visitor's zone.
    [InlineData("Europe/Oslo", "2026-11-30T07:00:00Z", "2026-11-29T23:00:00Z")]
    [InlineData("Europe/Oslo", "2026-11-29T23:30:00Z", "2026-11-29T23:00:00Z")]
    [InlineData("Pacific/Auckland", "2026-11-30T07:00:00Z", "2026-11-29T11:00:00Z")]
    [InlineData("America/New_York", "2026-11-30T03:00:00Z", "2026-11-29T05:00:00Z")]
    // DST change days: the day starts at the local midnight before the change.
    [InlineData("Europe/Oslo", "2026-03-29T12:00:00Z", "2026-03-28T23:00:00Z")]
    [InlineData("Europe/Oslo", "2026-10-25T12:00:00Z", "2026-10-24T22:00:00Z")]
    // Midnight in a gap (Santiago springs forward at 00:00): the day starts at 01:00 local.
    [InlineData("America/Santiago", "2026-09-06T12:00:00Z", "2026-09-06T04:00:00Z")]
    public void StartOfDay_IsTheLocalMidnight(string zone, string now, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected), IanaTimeZones.StartOfDay(DateTimeOffset.Parse(now), TimeZoneInfo.FindSystemTimeZoneById(zone)));

    [Fact]
    public void NewInfoScreen_StartsInTheFacilitysZone()
    {
        Assert.Equal("Asia/Tokyo", DisplayEditorDraft.New(Guid.NewGuid(), "Screen", "screen", "Asia/Tokyo").TimeZone);
        Assert.Equal(DisplayLimits.DefaultTimeZone, DisplayEditorDraft.New(Guid.NewGuid(), "Screen", "screen").TimeZone);
        Assert.Equal(DisplayLimits.DefaultTimeZone, DisplayEditorDraft.New(Guid.NewGuid(), "Screen", "screen", " ").TimeZone);
    }
}

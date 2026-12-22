using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.WebUI.Mud.Client.Privacy;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>The per-host default sport (docs/multi-sport-plan.md "Default sport per host").</summary>
public sealed class SiteSportTests
{
    [Theory]
    [InlineData(null, null, null, SportType.TrackCycling, SportType.TrackCycling)]
    [InlineData(null, "LongTrackSkating", null, SportType.LongTrackSkating, SportType.LongTrackSkating)]
    [InlineData(null, null, "LongTrackSkating", SportType.LongTrackSkating, SportType.LongTrackSkating)]
    [InlineData("TrackCycling", "LongTrackSkating", null, SportType.TrackCycling, SportType.LongTrackSkating)]
    [InlineData("LongTrackSkating", null, null, SportType.LongTrackSkating, SportType.TrackCycling)]
    // Anything that is not a known sport name is ignored, wherever it comes from.
    [InlineData("Curling", "longtrackskating", "42", SportType.TrackCycling, SportType.TrackCycling)]
    [InlineData("", "  ", "Other", SportType.Other, SportType.Other)]
    public void Resolve_PrefersTheVisitorsPickThenTheHostThenConfiguration(string? cookie, string? header, string? configured,
        SportType sport, SportType host) =>
        Assert.Equal(new SiteSport(sport, host), SiteSport.Resolve(cookie, header, configured));

    [Fact]
    public void Key_UsesTheSkatingWordingOnlyOnSkatingSitesAndOnlyWhereOneExists()
    {
        var skating = new SiteSport(SportType.LongTrackSkating, SportType.LongTrackSkating);
        Assert.Equal("AreaMyRiding_Skating", skating.Key("AreaMyRiding"));
        Assert.Equal("AreaResults", skating.Key("AreaResults"));
        Assert.Equal("AreaMyRiding", SiteSport.Default.Key("AreaMyRiding"));
    }

    [Fact]
    public void SkatingKeys_ExistInBothLanguages()
    {
        foreach (var file in new[] { "SharedResource.resx", "SharedResource.nb-NO.resx" })
        {
            var keys = System.Xml.Linq.XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Resources", file))
                .Root!.Elements("data").Select(data => (string)data.Attribute("name")!).ToHashSet();
            foreach (var key in SiteSport.SkatingKeys)
            {
                Assert.Contains(key, keys);
                Assert.Contains(key + "_Skating", keys);
            }
        }
    }

    [Fact]
    public void SportCookie_IsASessionBrowserPreference()
    {
        var cookie = CookieRegister.Find(SiteSport.Cookie)!;
        Assert.Equal((CookieCategory.Preference, CookieWriter.Browser, null), (cookie.Category, cookie.Writer, cookie.Lifetime));
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sport.js"));
        Assert.Contains("velotime-sport=", script);
        Assert.DoesNotContain("Max-Age=3", script);
        Assert.DoesNotContain("expires", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppShell_ReadsTheHeaderCookieAndSettingAndMarksSkatingForTheTokens()
    {
        var markup = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "App.razor"));
        Assert.Contains("data-vt-sport=", markup);
        Assert.Contains("SiteSport.Header", markup);
        Assert.Contains("SiteSport.Cookie", markup);
        Assert.Contains("SiteSport.DefaultSportSetting", markup);
        Assert.Contains("sport.js", markup);
    }
}

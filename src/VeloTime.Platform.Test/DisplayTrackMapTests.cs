using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components.Displays;
using VeloTime.WebUI.Mud.Client.Maps;
using VeloTime.WebUI.Mud.Components.Displays;

namespace VeloTime.Platform.Test;

/// <summary>The live track map panel (docs/track-map-plan.md, "Live track map on an info screen") as the server renders it.</summary>
public sealed class DisplayTrackMapTests
{
    [Fact]
    public void Sketch_LaysTheTrackAcrossTheScreenInsideItsMargins()
    {
        var sketch = TrackSketch.For([FacilityLiveSamples.Track]);
        var data = JsonDocument.Parse(sketch.Data).RootElement;
        var track = data.GetProperty("tracks")[0];
        var xy = track.GetProperty("xy").EnumerateArray().Select(value => value.GetDouble()).ToArray();
        var xs = xy.Where((_, i) => i % 2 == 0).ToArray();
        var ys = xy.Where((_, i) => i % 2 == 1).ToArray();
        // The oval lies at 35 degrees on the map; here its straights are level and it fills the width.
        Assert.Equal((150, 850), (Math.Round(xs.Min()), Math.Round(xs.Max())));
        Assert.True(ys.Max() - ys.Min() < xs.Max() - xs.Min());
        Assert.InRange(ys.Min(), 79, sketch.Height);
        Assert.InRange(ys.Max(), 0, sketch.Height - 79);
        Assert.Equal((true, 250.0), (track.GetProperty("closed").GetBoolean(), track.GetProperty("lap").GetDouble()));
        Assert.Equal([0.0, 125, 200], track.GetProperty("points").EnumerateArray().Select(point => point.GetProperty("at").GetDouble()));
        // The lap line and the timed 200 m point are marked; the untimed pursuit line is not.
        Assert.Equal([true, false], sketch.Bars.Select(bar => bar.Lap));
        Assert.Equal(["Finish", "200 m"], sketch.Labels.Select(label => label.Text));
        Assert.EndsWith(" Z", Assert.Single(sketch.Lines).Path);
    }

    [Fact]
    public void Sketch_KeepsAStraightOpenCourseInView()
    {
        var road = new DisplayTrackDTO(Guid.NewGuid(), false, 1000, [[10.0, 59.0], [10.0, 59.004], [10.0, 59.009]],
            [new(Guid.NewGuid(), "Start", 0, true), new(Guid.NewGuid(), "", 1000, true)]);
        var sketch = TrackSketch.For([road]);
        Assert.Equal(320, sketch.Height);
        Assert.DoesNotContain("Z", sketch.Lines[0].Path);
        Assert.DoesNotContain("NaN", sketch.Data);
        Assert.Equal(["Start"], sketch.Labels.Select(label => label.Text));
        Assert.Equal(2, sketch.Bars.Count);
    }

    [Fact]
    public async Task Screen_WithATrackMapFollowsTheFacilityLive()
    {
        var content = FacilityLiveSamples.Screen(DisplaySamples.Content(DateTimeOffset.UtcNow), alone: false);
        var html = await Render(content);
        Assert.Contains($"data-live-facility=\"{content.Facility.Id}\"", html);
        Assert.Contains("display-track.js", html);
        Assert.Contains("data-panel-kind=\"trackmap\"", html);
        Assert.Contains("Live on track", html);
        Assert.Contains("Riders show here on the live screen", html);
        Assert.Contains(">Finish</text>", html);
        Assert.Contains("data-count=\"{0} on track\"", html);
        // The screen's security policy allows no inline styles.
        Assert.DoesNotContain("style=", html);
    }

    [Fact]
    public async Task Panel_TellsTheScriptWhatToShowUnderEachName()
    {
        var content = FacilityLiveSamples.Screen(DisplaySamples.Content(DateTimeOffset.UtcNow, language: DisplayLanguage.NorwegianBokmal), alone: true, values: true);
        var html = await Render(content);
        Assert.Contains(">Under navnene: km/t · 200 m · runder</p>", html);
        // Several values are bare numbers, explained by the key.
        Assert.Equal(["speed", "time", "laps"], Values(html).GetProperty("show").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal((FacilityLiveSamples.Flying200, ",", "{0}", "{0}", "{0}", "–"), Texts(html));

        // One value has its unit; a time still needs the key, also for an item that is no longer timed here.
        html = await Render(With([DisplayRiderValue.Laps]));
        Assert.Equal((FacilityLiveSamples.Flying200, ",", "{0} km/t", "{0} runde", "{0} runder", ""), Texts(html));
        Assert.DoesNotContain("Under navnene", html);
        Assert.Contains(">Under navnene: tid</p>", await Render(With([DisplayRiderValue.Time], itemName: null)));
        Assert.DoesNotContain("data-values", await Render(FacilityLiveSamples.Screen(DisplaySamples.Content(DateTimeOffset.UtcNow), alone: true)));

        DisplayContentDTO With(DisplayRiderValue[] values, string? itemName = "200 m")
        {
            var panel = content.Pages[0].Panels[0];
            return content with { Pages = [content.Pages[0] with { Panels = [panel with { ItemName = itemName, Settings = panel.Settings with { RiderValues = values } }] }] };
        }
        static JsonElement Values(string page) => JsonDocument.Parse(Regex.Match(page, """data-values="(\{.*?\})"[\s>]""").Groups[1].Value).RootElement;
        static (Guid, string?, string?, string?, string?, string?) Texts(string page)
        {
            var values = Values(page);
            string? Text(string name) => values.GetProperty(name).GetString();
            return (values.GetProperty("item").GetGuid(), Text("point"), Text("speed"), Text("lap"), Text("laps"), Text("missing"));
        }
    }

    [Fact]
    public async Task Screen_WithoutATrackMapDoesNot()
    {
        var html = await Render(DisplaySamples.Content(DateTimeOffset.UtcNow));
        Assert.DoesNotContain("data-live-facility", html);
        Assert.DoesNotContain("display-track.js", html);
    }

    [Fact]
    public async Task BasicScreen_ShowsTheTrackWithoutScript()
    {
        var content = FacilityLiveSamples.Screen(DisplaySamples.Content(DateTimeOffset.UtcNow), alone: true);
        var html = await Render(content, new(0, 10, "/d/sample/b", DateTimeOffset.UtcNow));
        Assert.Contains("data-track-map", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public async Task Panel_WithoutAnOutlineSaysWhatIsMissing()
    {
        var content = FacilityLiveSamples.Screen(DisplaySamples.Content(DateTimeOffset.UtcNow, language: DisplayLanguage.NorwegianBokmal), alone: true);
        var missing = content.Pages[0].Panels[0] with { Status = DisplayPanelStatus.NotConfigured, Reason = DisplayPanelStatusReason.NoTrackOutline, TrackMap = null };
        var html = await Render(content with { Pages = [content.Pages[0] with { Panels = [missing] }] });
        Assert.Contains("er ikke tegnet på kartet ennå", html);
        // The outline may be drawn while the screen runs, so its script is there already.
        Assert.Contains("display-track.js", html);
    }

    private static async Task<string> Render(DisplayContentDTO content, DisplayScreen.BasicScreen? basic = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => WebUtility.HtmlDecode((await renderer.RenderComponentAsync<DisplayScreen>(
            ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(DisplayScreen.Content)] = content, [nameof(DisplayScreen.Basic)] = basic
            }))).ToHtmlString()));
    }
}

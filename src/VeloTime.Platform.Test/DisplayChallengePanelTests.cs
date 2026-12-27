using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor.Services;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components.Displays;

namespace VeloTime.Platform.Test;

/// <summary>The info screen challenge panel (docs/challenges-plan.md, phase 3), in the display's language.</summary>
public sealed class DisplayChallengePanelTests
{
    private static readonly DisplayChallengeDTO Laps = new(DisplayChallengeState.Running, "Christmas laps", "Julerunder", DisplayChallengeMetric.Laps, null,
        new DateTimeOffset(2026, 12, 23, 23, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero), [new(100, 4), new(300, 1)], 6,
        [new(1, "Ada", 312, 2), new(2, "Bea", 150, 1), new(3, "Cy", 120, 1), new(3, "Dag", 120, 1), new(5, "Eli", 1, 0)]);

    [Fact]
    public async Task Ranking_IsNamedAfterTheChallengeAndShowsItsPeriod()
    {
        var html = await Render(Panel(Laps), DisplayLanguage.NorwegianBokmal);
        Assert.Contains("Julerunder", html);
        Assert.Contains("24. des. 2026 – 31. des. 2026", html);
        Assert.Contains("Flest runder · 6 deltar", html);
        Assert.Contains("vt-display-podium-1", html);
        Assert.Contains("Eli", html);
        Assert.DoesNotContain("vt-display-winner", html);
        Assert.DoesNotContain("<svg", html);
        Assert.DoesNotContain("data-challenge-state", html);
    }

    [Fact]
    public async Task Goals_ShowHowManyReachedThemAndEachRidersWay()
    {
        var html = await Render(Panel(Laps, DisplayChallengeView.Goals), DisplayLanguage.English);
        Assert.Contains("300 laps", html);
        Assert.Contains("4 reached it", html);
        Assert.Contains("Towards 300 laps", html);
        // 150 of 300 laps, and never past the end; the first goal is marked on the way.
        Assert.Contains("vt-display-progress-far\" width=\"50\"", html);
        Assert.Contains("vt-display-progress-far\" width=\"100\"", html);
        Assert.Contains("vt-display-progress-goal\" x=\"33.33\"", html);
        // The screen's content policy refuses inline styles.
        Assert.DoesNotContain("style=", html);
    }

    [Theory]
    [InlineData(DisplayChallengeState.Settling, "Ended, waiting for late rides")]
    [InlineData(DisplayChallengeState.Final, "Final result")]
    public async Task Afterwards_BothViewsShowTheWinnersAboveTheRest(DisplayChallengeState state, string text)
    {
        foreach (var view in Enum.GetValues<DisplayChallengeView>())
        {
            var html = await Render(Panel(Laps with { State = state }, view), DisplayLanguage.English);
            Assert.Contains(text, html);
            Assert.Contains("vt-display-winner-1", html);
            Assert.Contains("312 laps", html);
            Assert.True(html.IndexOf(">Cy<", StringComparison.Ordinal) < html.IndexOf("role=\"table\"", StringComparison.Ordinal));
            // The other rider in third place leads the list below.
            Assert.True(html.IndexOf(">Dag<", StringComparison.Ordinal) > html.IndexOf("role=\"table\"", StringComparison.Ordinal));
            Assert.DoesNotContain("vt-display-challenge-goal", html);
        }
    }

    [Fact]
    public async Task Upcoming_SaysWhenItStarts()
    {
        var html = await Render(Panel(Laps with { State = DisplayChallengeState.Upcoming, Rows = [], RiderCount = 0 }, DisplayChallengeView.Goals), DisplayLanguage.English);
        Assert.Contains("Starts 24 Dec 2026", html);
        Assert.Contains("The ranking shows here when the challenge has started", html);
        Assert.Contains("300 laps", html);
        Assert.DoesNotContain("reached it", html);
        Assert.DoesNotContain("taking part", html);
    }

    [Fact]
    public async Task BestTime_ShowsTimesAndNoBars()
    {
        var html = await Render(Panel(Laps with
        {
            Metric = DisplayChallengeMetric.BestTime, ItemName = "200 m", Goals = [new(13, 2), new(12, 1)], Rows = [new(1, "Ada", 11.98, 2), new(2, "Bea", 12.5, 1)]
        }, DisplayChallengeView.Goals), DisplayLanguage.English);
        Assert.Contains("Best time, 200 m", html);
        Assert.Contains("11.98", html);
        Assert.DoesNotContain("<svg", html);
    }

    [Fact]
    public async Task WithoutGoals_TheGoalsViewIsTheRanking()
    {
        var html = await Render(Panel(Laps with { Goals = [] }, DisplayChallengeView.Goals), DisplayLanguage.English);
        Assert.Contains("vt-display-podium-1", html);
        Assert.DoesNotContain("<svg", html);
    }

    [Fact]
    public async Task Teams_AreCountedNamedAsTeamsAndMeasuredAgainstTheirOwnGoals()
    {
        var teams = Laps with { TeamCount = 2, Goals = [new(300, 1), new(600, 0)], Rows = [new(1, "Spin doctors", 312, 1), new(2, "Watt and see", 150, 0)] };
        var html = await Render(Panel(teams, DisplayChallengeView.Goals), DisplayLanguage.NorwegianBokmal);
        Assert.Contains("2 lag · 6 deltar", html);
        Assert.Contains(">Lag<", html);
        Assert.Contains("Spin doctors", html);
        Assert.Contains("mot 600", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("class=\"vt-display-progress-far\" width=\"25\"", html);
        Assert.DoesNotContain("vt-display-progress-far", await Render(Panel(teams with { Goals = [] }, DisplayChallengeView.Goals), DisplayLanguage.English));
        Assert.Contains("1 team · 6 taking part", await Render(Panel(teams with { TeamCount = 1 }), DisplayLanguage.English));
    }

    [Fact]
    public async Task ChallengeThatIsGone_SaysWhy()
    {
        var html = await Render(new(Guid.NewGuid(), 0, DisplayPanelKind.Challenge, null, new(), DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.ChallengeNotAvailable), DisplayLanguage.English);
        Assert.Contains("This challenge is cancelled or no longer includes this facility", html);
    }

    private static DisplayContentPanelDTO Panel(DisplayChallengeDTO challenge, DisplayChallengeView view = DisplayChallengeView.Ranking) =>
        new(Guid.NewGuid(), 0, DisplayPanelKind.Challenge, null, new(ChallengeId: Guid.NewGuid(), ChallengeView: view, Rows: 10, ColumnCount: 1), DisplayPanelStatus.Ok, Challenge: challenge);

    private static async Task<string> Render(DisplayContentPanelDTO panel, DisplayLanguage language)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<DisplayPanel>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(DisplayPanel.Panel)] = panel,
                [nameof(DisplayPanel.Format)] = DisplayFormat.For(language, "Europe/Oslo"),
                [nameof(DisplayPanel.AssetUrl)] = (Func<Guid, string>)(id => $"/assets/{id}"),
            }));
            await root.QuiescenceTask;
            return System.Net.WebUtility.HtmlDecode(root.ToHtmlString());
        });
    }
}

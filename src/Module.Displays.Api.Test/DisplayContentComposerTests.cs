using System.Web;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Displays.Content;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using static VeloTime.Module.Displays.Api.Test.DisplayRulesTests;

namespace VeloTime.Module.Displays.Api.Test;

public sealed class DisplayContentComposerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-29T10:00:00Z");
    private static readonly Guid Asset = Guid.Parse("0a000000-0000-4000-8000-000000000001");
    private static readonly Guid DisplayId = Guid.Parse("0d000000-0000-4000-8000-000000000001");

    private readonly FakeDependencies fake = new();
    private readonly RecordingHybridCache cache = new();
    private readonly TestClock clock = new(Now);

    private DisplayContentComposer Composer() =>
        new(fake.StatisticsClient(), fake.FacilitiesClient(), fake.NotificationsClient(), fake.ConditionsClient(), fake.ChallengesClient(), cache, clock, NullLogger<DisplayContentComposer>.Instance);

    internal static DisplayDraftDTO AllKinds(int refreshSeconds = 10) => Normalised(Draft(
        Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.LatestResults, new(ItemId: FakeDependencies.Item200, Rows: 5, HighlightSeconds: 60,
                Columns: [DisplayResultColumn.Time, DisplayResultColumn.Split])),
            Panel(1, DisplayPanelKind.Leaderboard, new(ItemId: FakeDependencies.Item200, Period: new(DisplayPeriodKind.Today))) with { Title = "Today" }),
        Page(DisplayPageLayout.Grid2x2,
            Panel(3, DisplayPanelKind.Image, new(AssetId: Asset, Fit: DisplayImageFit.Fill)),
            Panel(0, DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.Season), Measure: DisplayLapMeasure.Distance, Rows: 12)),
            Panel(1, DisplayPanelKind.Activity, new(Period: new(DisplayPeriodKind.Today))),
            Panel(2, DisplayPanelKind.Text, new(Text: "**Velkommen**\nGod tur"))) with { Title = "Records", DurationSeconds = 20 })
        with { RefreshSeconds = refreshSeconds });

    private static DisplayDraftDTO Normalised(DisplayDraftDTO draft) =>
        DisplayRules.Normalize(draft, out var errors) ?? throw new InvalidOperationException(string.Join(", ", errors.Keys));

    /// <summary>A saved display: pages and panels with ids.</summary>
    internal static PublicDisplayDTO Saved(DisplayDraftDTO draft, long version = 1) => new(DisplayId, version, draft.FacilityId, draft.Slug,
        draft.Name, draft.Theme, draft.Language, draft.TimeZone, draft.SeasonStartMonth, draft.SeasonEndMonth, draft.RefreshSeconds,
        draft.Header, draft.Footer,
        draft.Pages.Select((p, i) => p with
        {
            Id = Guid.Parse($"0b000000-0000-4000-8000-{i:x12}"),
            Panels = p.Panels.Select(x => x with { Id = Guid.Parse($"0c000000-0000-4000-8{i:x3}-{x.Slot:x12}") }).ToArray()
        }).ToArray(), Now);

    private void SeedLatest()
    {
        fake.Latest.Add(FakeDependencies.Entry(Guid.Parse("0e100000-0000-4000-8000-000000000001"), "Ada", TimeSpan.FromSeconds(11.4),
            Now.AddSeconds(-30), TimeSpan.FromSeconds(5.6), TimeSpan.FromSeconds(5.8)));
        fake.Latest.Add(FakeDependencies.Entry(Guid.Parse("0e100000-0000-4000-8000-000000000002"), "Bea", TimeSpan.FromSeconds(12),
            Now.AddMinutes(-5), [], [(100, TimeSpan.FromSeconds(6.1))]));
    }

    [Fact]
    public async Task ThresholdsAreSentToStatistics()
    {
        var display = Saved(Normalised(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.LatestResults, new(ItemId: FakeDependencies.Item200,
                Threshold: new(DisplayThresholdDirection.Better, 12))),
            Panel(1, DisplayPanelKind.Leaderboard, new(ItemId: FakeDependencies.Item200, Period: new(DisplayPeriodKind.Today),
                Threshold: new(DisplayThresholdDirection.Worse, 13.25)))))));
        var content = await Composer().ComposeAsync(display);

        Assert.All(content.Pages[0].Panels, p => Assert.Equal(DisplayPanelStatus.Ok, p.Status));
        var latest = HttpUtility.ParseQueryString(Assert.Single(fake.Calls("latest")).Query);
        Assert.Equal(("12", null), (latest["durationBelow"], latest["durationAbove"]));
        var leaderboard = HttpUtility.ParseQueryString(Assert.Single(fake.Calls("leaderboard")).Query);
        Assert.Equal((null, "13.25"), (leaderboard["durationBelow"], leaderboard["durationAbove"]));
    }

    [Fact]
    public async Task HidingDernyPacedTimesIsSentToStatistics()
    {
        var display = Saved(Normalised(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.LatestResults, new(ItemId: FakeDependencies.Item200, ExcludeDernyPaced: true)),
            Panel(1, DisplayPanelKind.Leaderboard, new(ItemId: FakeDependencies.Item200, Period: new(DisplayPeriodKind.Today)))))));
        Assert.True(display.Pages[0].Panels[0].Settings.ExcludeDernyPaced);
        Assert.Null(display.Pages[0].Panels[1].Settings.ExcludeDernyPaced);
        await Composer().ComposeAsync(display);

        Assert.Equal("true", HttpUtility.ParseQueryString(Assert.Single(fake.Calls("latest")).Query)["excludeDernyPaced"]);
        Assert.Null(HttpUtility.ParseQueryString(Assert.Single(fake.Calls("leaderboard")).Query)["excludeDernyPaced"]);
    }

    [Fact]
    public async Task BirthdayAndBestOfDayFlagsFollowStatisticsInTheDisplaysZone()
    {
        fake.Latest.Add(new
        {
            id = Guid.Parse("0e100000-0000-4000-8000-000000000003"), profileName = "Cake", duration = "00:00:11", speedMetresPerSecond = 18.2,
            distanceMetres = 200.0, timeEnd = Now.AddMinutes(-1), splitDurations = Array.Empty<string>(), isBirthday = true, isBestOfDay = true
        });
        var shown = Saved(Normalised(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.LatestResults, new(ItemId: FakeDependencies.Item200)),
            Panel(1, DisplayPanelKind.LatestResults, new(ItemId: FakeDependencies.Item200, HideBestOfDay: true))))));
        Assert.Null(shown.Pages[0].Panels[0].Settings.HideBestOfDay);
        Assert.True(shown.Pages[0].Panels[1].Settings.HideBestOfDay);

        var content = await Composer().ComposeAsync(shown);

        Assert.All(fake.Calls("latest"), call => Assert.Equal("Europe/Oslo", HttpUtility.ParseQueryString(call.Query)["timeZone"]));
        var marked = Assert.Single(content.Pages[0].Panels[0].LatestResults!.Rows);
        Assert.Equal((true, true), (marked.IsBirthday, marked.IsBestOfDay));
        // The panel switch hides only the day's best; the birthday stays.
        var hidden = Assert.Single(content.Pages[0].Panels[1].LatestResults!.Rows);
        Assert.Equal((true, false), (hidden.IsBirthday, hidden.IsBestOfDay));
    }

    [Fact]
    public async Task DernyPacedTimesAreMarkedOnLatestResultsAndLeaderboards()
    {
        object Entry(int id, string name, bool paced) => new
        {
            id = Guid.Parse($"0e200000-0000-4000-8000-{id:x12}"), profileName = name, duration = "00:00:11", speedMetresPerSecond = 18.2,
            distanceMetres = 200.0, timeEnd = Now.AddMinutes(-id), splitDurations = Array.Empty<string>(), dernyPaced = paced
        };
        fake.Latest.Add(Entry(1, "Paced", true));
        fake.Latest.Add(Entry(2, "Alone", false));
        var content = await Composer().ComposeAsync(Saved(Normalised(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.LatestResults, new(ItemId: FakeDependencies.Item200)),
            Panel(1, DisplayPanelKind.Leaderboard, new(ItemId: FakeDependencies.Item200, Period: new(DisplayPeriodKind.Today))))))));

        Assert.Equal([("Paced", true), ("Alone", false)],
            content.Pages[0].Panels[0].LatestResults!.Rows.Select(row => (row.ProfileName, row.DernyPaced)));
        Assert.Equal([("Ada", false), ("Bea", false), ("Cy", true)],
            content.Pages[0].Panels[1].Leaderboard!.Rows.Select(row => (row.ProfileName, row.DernyPaced)));
    }

    [Fact]
    public async Task DayColumnsAskStatisticsForEachRidersBestAndLapsToday()
    {
        fake.Latest.Add(new
        {
            id = Guid.Parse("0e100000-0000-4000-8000-000000000004"), profileName = "Steady", duration = "00:00:12.5", speedMetresPerSecond = 16.0,
            distanceMetres = 200.0, timeEnd = Now.AddMinutes(-1), splitDurations = Array.Empty<string>(), riderDayBest = "00:00:11.25", riderLapCount = 42
        });
        var shown = Saved(Normalised(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.LatestResults, new(ItemId: FakeDependencies.Item200,
                Columns: [DisplayResultColumn.Time, DisplayResultColumn.DayBest, DisplayResultColumn.LapsToday])),
            Panel(1, DisplayPanelKind.LatestResults, new(ItemId: FakeDependencies.Item200, Rows: 9))))));

        var content = await Composer().ComposeAsync(shown);

        var queries = fake.Calls("latest").Select(call => HttpUtility.ParseQueryString(call.Query)).ToList();
        var asked = Assert.Single(queries, query => query["riderDayBest"] is not null);
        Assert.Equal(("true", "true", "Europe/Oslo"), (asked["riderDayBest"], asked["riderLapCount"], asked["timeZone"]));
        Assert.Single(queries, query => query["riderDayBest"] is null && query["riderLapCount"] is null);
        var row = Assert.Single(content.Pages[0].Panels[0].LatestResults!.Rows);
        Assert.Equal((TimeSpan.FromSeconds(11.25), 42L), (row.RiderDayBest, row.RiderLapCount));
    }

    [Fact]
    public async Task CarriesTheFacilitySport()
    {
        SeedLatest();
        fake.FacilitySport = "LongTrackSkating";

        var content = await Composer().ComposeAsync(Saved(AllKinds()));

        Assert.Equal("LongTrackSkating", content.Facility.Sport);
    }

    [Fact]
    public async Task ComposesEveryPanelKind()
    {
        SeedLatest();
        var display = Saved(AllKinds());
        var content = await Composer().ComposeAsync(display);

        Assert.Equal((DisplayId, 1L, "sola-arena", false), (content.Id, content.Version, content.Slug, content.IsPreview));
        Assert.Equal(Now, content.GeneratedAtUtc);
        Assert.Equal(new DisplayContentFacilityDTO(FakeDependencies.FacilityId, "Sola Arena", "TrackCycling"), content.Facility);
        Assert.Equal("Europe/Oslo", content.TimeZone);
        Assert.Equal([0, 1], content.Pages.Select(p => p.Order));
        Assert.Equal((display.Pages[1].Id!.Value, "Records", 20, DisplayPageLayout.Grid2x2),
            (content.Pages[1].Id, content.Pages[1].Title, content.Pages[1].DurationSeconds, content.Pages[1].Layout));
        Assert.All(content.Pages.SelectMany(p => p.Panels), p => Assert.Equal(DisplayPanelStatus.Ok, p.Status));

        var latest = content.Pages[0].Panels[0];
        Assert.Equal((DisplayPanelKind.LatestResults, "200m", null), (latest.Kind, latest.ItemName, latest.Period));
        Assert.Equal([DisplayResultColumn.Time, DisplayResultColumn.Split], latest.Settings.Columns);
        var rows = latest.LatestResults!.Rows;
        Assert.Equal(["Ada", "Bea"], rows.Select(r => r.ProfileName));
        Assert.Equal([true, false], rows.Select(r => r.IsNew));
        Assert.Equal([TimeSpan.FromSeconds(5.6), TimeSpan.FromSeconds(5.8)], rows[0].SplitDurations);
        Assert.Empty(rows[1].SplitDurations);
        Assert.Empty(rows[0].Intermediates);
        Assert.Equal([new DisplayIntermediateTimeDTO(100, TimeSpan.FromSeconds(6.1))], rows[1].Intermediates);
        Assert.Equal(TimeSpan.FromSeconds(11.4), rows[0].Duration);
        Assert.Equal(200 / 11.4, rows[0].SpeedMetresPerSecond, 6);
        Assert.Equal(Now.AddSeconds(-30), rows[0].TimeEndUtc);
        Assert.Null(latest.Leaderboard);
        var latestQuery = HttpUtility.ParseQueryString(Assert.Single(fake.Calls("latest")).Query);
        Assert.Equal((FakeDependencies.Item200.ToString("D"), "5"), (latestQuery["itemId"], latestQuery["limit"]));
        Assert.Null(latestQuery["durationBelow"]);
        Assert.Null(latestQuery["durationAbove"]);

        var leaderboard = content.Pages[0].Panels[1];
        Assert.Equal("Today", leaderboard.Title);
        Assert.Equal(new DisplayResolvedPeriodDTO(DisplayPeriodKind.Today, DateTimeOffset.Parse("2026-11-28T23:00:00Z"),
            DateTimeOffset.Parse("2026-11-29T23:00:00Z")), leaderboard.Period);
        Assert.Equal([1, 1, 3], leaderboard.Leaderboard!.Rows.Select(r => r.Rank));
        Assert.Equal(TimeSpan.FromSeconds(11.5), leaderboard.Leaderboard.Rows[0].Duration);
        var leaderboardQuery = HttpUtility.ParseQueryString(Assert.Single(fake.Calls("leaderboard")).Query);
        Assert.Equal("2026-11-28T23:00:00.0000000+00:00", leaderboardQuery["from"]);
        Assert.Equal("2026-11-29T23:00:00.0000000+00:00", leaderboardQuery["to"]);
        Assert.Equal("10", leaderboardQuery["limit"]);
        Assert.Contains("%2B00%3A00", Assert.Single(fake.Calls("leaderboard")).Query);

        var panels = content.Pages[1].Panels;
        Assert.Equal([0, 1, 2, 3], panels.Select(p => p.Slot));
        var lap = panels[0];
        Assert.Equal((2026, 2027), (lap.Period!.SeasonStartYear, lap.Period.SeasonEndYear));
        Assert.Equal(new DisplayLapTotalsDTO(true, DisplayLapMeasure.Distance, []) with { Rows = lap.LapTotals!.Rows }, lap.LapTotals);
        Assert.Equal(new DisplayLapTotalsRowDTO(1, "Ada", 42, 10_500), Assert.Single(lap.LapTotals.Rows));
        var lapQuery = HttpUtility.ParseQueryString(Assert.Single(fake.Calls("lap-totals")).Query);
        Assert.Equal(("distance", "12", "2026-08-31T22:00:00.0000000+00:00"), (lapQuery["measure"], lapQuery["limit"], lapQuery["from"]));

        var activity = panels[1];
        Assert.Equal(new DisplayActivityDTO(2, 7, 5, 123_456.5, TimeSpan.FromMinutes(2)), activity.Activity);
        // The generated client sends UTC round-trip instants with their offset; the window ends now, not at local midnight.
        var activityQuery = HttpUtility.ParseQueryString(Assert.Single(fake.Calls("activity")).Query);
        Assert.Equal(("2026-11-28T23:00:00.0000000+00:00", "2026-11-29T10:00:00.0000000+00:00", FakeDependencies.FacilityId.ToString("D")),
            (activityQuery["from"], activityQuery["to"], activityQuery["facilityId"]));

        Assert.Equal(new DisplayTextDTO("**Velkommen**\nGod tur"), panels[2].Text);
        Assert.Equal(new DisplayImageDTO(Asset, DisplayImageFit.Fill), panels[3].Image);
        Assert.Equal(1, fake.Count("discovery"));
        Assert.Equal(1, fake.Count("facility"));
    }

    [Fact]
    public async Task PanelsAreCachedPerDisplayVersionPanelAndPeriod()
    {
        SeedLatest();
        var display = Saved(AllKinds(refreshSeconds: 30));
        await Composer().ComposeAsync(display);
        var requests = fake.Requests.Count;
        var second = await Composer().ComposeAsync(display);
        Assert.Equal(requests, fake.Requests.Count);
        Assert.Equal([true, false], second.Pages[0].Panels[0].LatestResults!.Rows.Select(r => r.IsNew));

        // IsNew is computed per request from the cached rows, not cached.
        clock.Now = Now.AddSeconds(40);
        var later = await Composer().ComposeAsync(display);
        Assert.Equal([false, false], later.Pages[0].Panels[0].LatestResults!.Rows.Select(r => r.IsNew));
        Assert.Equal(requests, fake.Requests.Count);

        var panelReads = cache.Reads.Where(r => r.Key.StartsWith("velotime:displays:panel:v1:", StringComparison.Ordinal)).ToArray();
        Assert.All(panelReads, r => Assert.Equal((TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)),
            (r.Options!.Expiration, r.Options.LocalCacheExpiration)));
        var panel = display.Pages[0].Panels[1];
        Assert.Contains(panelReads, r => r.Key ==
            $"velotime:displays:panel:v1:{DisplayId:D}:1:{panel.Id:D}:{DateTimeOffset.Parse("2026-11-28T23:00:00Z").UtcTicks}:{DateTimeOffset.Parse("2026-11-29T23:00:00Z").UtcTicks}");
        Assert.Contains(cache.Reads, r => r.Key == $"velotime:displays:facility-name:v1:{FakeDependencies.FacilityId:D}"
            && r.Options!.Expiration == TimeSpan.FromSeconds(60));

        // A new version is a new key.
        await Composer().ComposeAsync(Saved(AllKinds(), version: 2));
        Assert.Equal(2, fake.Count("leaderboard"));
        // A new local day is a new period, so a new key.
        clock.Now = DateTimeOffset.Parse("2026-11-29T23:30:00Z");
        await Composer().ComposeAsync(Saved(AllKinds(), version: 2));
        Assert.Equal(3, fake.Count("leaderboard"));
    }

    [Fact]
    public async Task ShortRefreshShortensThePanelLifetime()
    {
        await Composer().ComposeAsync(Saved(AllKinds(refreshSeconds: 5)));
        Assert.All(cache.Reads.Where(r => r.Key.Contains(":panel:", StringComparison.Ordinal)),
            r => Assert.Equal(TimeSpan.FromSeconds(5), r.Options!.Expiration));
        Assert.Equal(TimeSpan.FromSeconds(10), DisplayContentCache.PanelLifetime(120));
    }

    [Fact]
    public async Task DependencyFailureMakesOnlyThatPanelUnavailable()
    {
        SeedLatest();
        fake.Fail("leaderboard", "facility");
        var display = Saved(AllKinds());
        var content = await Composer().ComposeAsync(display);

        var leaderboard = content.Pages[0].Panels[1];
        Assert.Equal((DisplayPanelStatus.Unavailable, DisplayPanelStatusReason.DependencyFailed), (leaderboard.Status, leaderboard.Reason));
        Assert.Null(leaderboard.Leaderboard);
        Assert.NotNull(leaderboard.Period);
        Assert.Null(content.Facility.Name);
        Assert.Equal(DisplayPanelStatus.Ok, content.Pages[0].Panels[0].Status);
        Assert.All(content.Pages[1].Panels, p => Assert.Equal(DisplayPanelStatus.Ok, p.Status));

        // The failure is kept for a few seconds only, so a second screen does not hammer Statistics meanwhile.
        var failureWrites = cache.Writes.Where(w => !w.Key.EndsWith(":last-good", StringComparison.Ordinal)
            && (w.Key.Contains(":panel:", StringComparison.Ordinal) || w.Key.Contains(":facility-name:", StringComparison.Ordinal))).ToArray();
        Assert.Equal(2, failureWrites.Length);
        Assert.All(failureWrites, w => Assert.Equal(TimeSpan.FromSeconds(3), w.Options!.Expiration));
        var calls = fake.Count("leaderboard");
        Assert.Equal(DisplayPanelStatus.Unavailable, (await Composer().ComposeAsync(display)).Pages[0].Panels[1].Status);
        Assert.Equal(calls, fake.Count("leaderboard"));
    }

    [Fact]
    public async Task FailedReadServesTheLastGoodPanelData()
    {
        SeedLatest();
        var display = Saved(AllKinds());
        var first = (await Composer().ComposeAsync(display)).Pages[0].Panels[1];
        Assert.Equal(DisplayPanelStatus.Ok, first.Status);
        var key = DisplayContentCache.Panel(display.Id, display.Version, first.Id, first.Period);
        Assert.Contains(cache.Writes, w => w.Key == DisplayContentCache.LastGood(key)
            && w.Options!.Expiration == DisplayContentCache.LastGoodLifetime);

        // The panel's short-lived entry expires and Statistics then fails (or times out): the screen keeps the last
        // good rows instead of an unavailable panel.
        await cache.RemoveAsync(key);
        fake.Fail("leaderboard");
        var stale = (await Composer().ComposeAsync(display)).Pages[0].Panels[1];
        Assert.Equal(DisplayPanelStatus.Ok, stale.Status);
        Assert.Equal(["Ada", "Bea", "Cy"], stale.Leaderboard!.Rows.Select(r => r.ProfileName));

        // Another period has no last good data of its own, so it is unavailable.
        clock.Now = DateTimeOffset.Parse("2026-11-29T23:30:00Z");
        Assert.Equal(DisplayPanelStatus.Unavailable, (await Composer().ComposeAsync(display)).Pages[0].Panels[1].Status);
    }

    [Fact]
    public async Task NotConfiguredPanels()
    {
        fake.Items.Remove(FakeDependencies.Item200);
        fake.LapItemAvailable = false;
        var draft = AllKinds();
        var longActivity = draft with
        {
            Pages = [.. draft.Pages, Page(DisplayPageLayout.ThreeColumns,
                Panel(0, DisplayPanelKind.Activity, new(Period: new(DisplayPeriodKind.Season))),
                Panel(1, DisplayPanelKind.Activity, new(Period: new(DisplayPeriodKind.AllTime))),
                // October holds 31 days and a DST hour: still summarised (clamped to 31 days).
                Panel(2, DisplayPanelKind.Activity, new(Period: new(DisplayPeriodKind.LastNDays, Days: 31))))]
        };
        clock.Now = DateTimeOffset.Parse("2026-10-31T22:30:00Z");
        var content = await Composer().ComposeAsync(Saved(Normalised(longActivity)));

        Assert.All(content.Pages[0].Panels, p =>
            Assert.Equal((DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.ItemNotAtFacility), (p.Status, p.Reason)));
        Assert.Equal(0, fake.Count("latest") + fake.Count("leaderboard"));

        var lap = content.Pages[1].Panels[0];
        Assert.Equal((DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoDefaultLapItem), (lap.Status, lap.Reason));
        Assert.False(lap.LapTotals!.IsAvailable);
        Assert.Empty(lap.LapTotals.Rows);

        var activity = content.Pages[2].Panels;
        Assert.All(activity.Take(2), p =>
            Assert.Equal((DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.PeriodTooLong, null), (p.Status, p.Reason, p.Activity)));
        Assert.Equal(DisplayPanelStatus.Ok, activity[2].Status);
        // Two activity calls: today on page 2 and the clamped 31 days (no call for the too-long periods).
        Assert.Equal(2, fake.Count("activity"));
        var clamped = fake.Calls("activity").Select(u => HttpUtility.ParseQueryString(u.Query))
            .Single(q => q["from"] != "2026-10-31T23:00:00.0000000+00:00" && q["from"] != "2026-10-30T23:00:00.0000000+00:00");
        Assert.Equal(TimeSpan.FromDays(31), DateTimeOffset.Parse(clamped["to"]!) - DateTimeOffset.Parse(clamped["from"]!));
    }

    [Fact]
    public async Task DiscoveryFailureStillReadsItemPanels()
    {
        SeedLatest();
        fake.Fail("discovery");
        var content = await Composer().ComposeAsync(Saved(AllKinds()));
        var latest = content.Pages[0].Panels[0];
        Assert.Equal((DisplayPanelStatus.Ok, null), (latest.Status, latest.ItemName));
        Assert.Equal(2, latest.LatestResults!.Rows.Count);
    }

    [Fact]
    public async Task ConditionsPanelShowsTheFacilityConditionsAndSurvivesTheCache()
    {
        var draft = Normalised(Draft(Page(DisplayPageLayout.Single, Panel(0, DisplayPanelKind.Conditions, new()))));
        var panel = (await Composer().ComposeAsync(Saved(draft))).Pages[0].Panels[0];
        Assert.Equal(DisplayPanelStatus.Ok, panel.Status);
        var conditions = panel.Conditions!;
        Assert.True(conditions.Indoor);
        Assert.Equal((1.172, true, 1.181), (conditions.AirDensity, conditions.AirDensityEstimated, conditions.AirDensityMean));
        Assert.Equal((99790.0, 295.15, 275.25), (conditions.Pressure, conditions.Temperature, conditions.OutsideTemperature));
        Assert.Equal(("MET Norway", "https://www.met.no/en"), (conditions.Credit, conditions.CreditUrl));
        Assert.Single(fake.Calls("current"), uri => uri.AbsolutePath == $"/api/conditions/facilities/{FakeDependencies.FacilityId}/current");

        // A second composer reads the cached panel back from the distributed layer.
        var again = (await Composer().ComposeAsync(Saved(draft))).Pages[0].Panels[0];
        Assert.Equal(conditions, again.Conditions);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.NotFound)]
    [InlineData(System.Net.HttpStatusCode.PaymentRequired)]
    public async Task ConditionsPanelWithoutConditionsIsNotConfigured(System.Net.HttpStatusCode status)
    {
        fake.ConditionsStatus = status;
        var draft = Normalised(Draft(Page(DisplayPageLayout.Single, Panel(0, DisplayPanelKind.Conditions, new()))));
        var panel = (await Composer().ComposeAsync(Saved(draft))).Pages[0].Panels[0];
        Assert.Equal((DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoConditions, null),
            (panel.Status, panel.Reason, panel.Conditions));
    }

    [Fact]
    public async Task ConditionsPanelIsUnavailableWhenConditionsFails()
    {
        fake.Fail("current");
        var draft = Normalised(Draft(Page(DisplayPageLayout.Single, Panel(0, DisplayPanelKind.Conditions, new()))));
        var panel = (await Composer().ComposeAsync(Saved(draft))).Pages[0].Panels[0];
        Assert.Equal((DisplayPanelStatus.Unavailable, DisplayPanelStatusReason.DependencyFailed), (panel.Status, panel.Reason));
    }

    private static readonly Guid Oval = Guid.Parse("0d000000-0000-4000-8000-000000000001");

    private static readonly Guid Challenge = Guid.Parse("0c4a0000-0000-4000-8000-000000000001");
    private async Task<DisplayContentPanelDTO> ChallengePanel(bool? teams = null) => (await Composer().ComposeAsync(Saved(Normalised(
        Draft(Page(DisplayPageLayout.Single, Panel(0, DisplayPanelKind.Challenge, new(ChallengeId: Challenge, Rows: 24, ChallengeTeams: teams))))), teams == true ? 2 : 1))).Pages[0].Panels[0];

    [Fact]
    public async Task ChallengePanelHoldsTheChallengeAndSurvivesTheCache()
    {
        await ChallengePanel();
        // The second composition reads the cached panel back.
        var panel = await ChallengePanel();
        var call = Assert.Single(fake.Calls("challenge"));
        Assert.Equal($"/api/challenges/screens/{FakeDependencies.FacilityId}/{Challenge}?rows=24", call.PathAndQuery);
        Assert.Equal(DisplayPanelStatus.Ok, panel.Status);
        var challenge = panel.Challenge!;
        Assert.Equal((DisplayChallengeState.Running, "Christmas laps", "Julerunder", DisplayChallengeMetric.Laps, 4),
            (challenge.State, challenge.EnglishName, challenge.NorwegianName, challenge.Metric, challenge.RiderCount));
        Assert.Equal([(100d, 2), (300d, 1)], challenge.Goals.Select(g => (g.Target, g.ReachedCount)));
        Assert.Equal([(1, "Ada", 312d, 2), (2, "Bea", 104d, 1)], challenge.Rows.Select(r => (r.Rank, r.ProfileName, r.Score, r.GoalLevel)));
    }

    [Fact]
    public async Task ChallengePanelOfTeamsAsksForThemAndKeepsTheCount()
    {
        var riders = await ChallengePanel();
        Assert.Null(riders.Challenge!.TeamCount);
        fake.Challenge = new
        {
            state = VeloTime.Module.Challenges.Interface.ChallengeState.Running, englishName = "Christmas laps", norwegianName = "Julerunder", metric = VeloTime.Module.Challenges.Interface.ChallengeMetric.Laps,
            from = "2026-11-23T23:00:00+00:00", to = "2026-11-30T23:00:00+00:00", goals = Array.Empty<object>(), riderCount = 4, teamCount = 2,
            rows = new[] { new { rank = 1, riderName = "Spin doctors", score = 312.0, goalLevel = 0 } }
        };
        // Saving the change gave the screen a new version.
        var teams = await ChallengePanel(true);
        Assert.Equal($"/api/challenges/screens/{FakeDependencies.FacilityId}/{Challenge}?rows=24&teams=true", fake.Calls("challenge").Last().PathAndQuery);
        Assert.Equal((2, "Spin doctors"), (teams.Challenge!.TeamCount, Assert.Single(teams.Challenge.Rows).ProfileName));
    }

    [Fact]
    public async Task ChallengePanelSaysWhenTheChallengeIsGoneAndWhenChallengesFails()
    {
        fake.Challenge = null;
        var gone = await ChallengePanel();
        Assert.Equal((DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.ChallengeNotAvailable, null), (gone.Status, gone.Reason, gone.Challenge));
        clock.Now = Now.AddMinutes(1);
        await cache.RemoveByTagAsync("*");
        fake.Fail("challenge");
        var failed = await ChallengePanel();
        Assert.Equal((DisplayPanelStatus.Unavailable, DisplayPanelStatusReason.DependencyFailed), (failed.Status, failed.Reason));
    }

    private async Task<DisplayContentPanelDTO> TrackMapPanel() => (await Composer().ComposeAsync(Saved(Normalised(
        Draft(Page(DisplayPageLayout.Single, Panel(0, DisplayPanelKind.TrackMap, new()))))))).Pages[0].Panels[0];

    [Fact]
    public async Task TrackMapPanelHoldsTheLayoutsInUseAndSurvivesTheCache()
    {
        var road = Guid.Parse("0d000000-0000-4000-8000-000000000002");
        fake.Layouts.AddRange([FakeDependencies.Layout(road, open: true), FakeDependencies.Layout(Oval),
            FakeDependencies.Layout(Guid.NewGuid(), inUse: false), FakeDependencies.Layout(Guid.NewGuid(), outline: false)]);
        await TrackMapPanel();
        // The second composition reads the cached panel back.
        var panel = await TrackMapPanel();
        Assert.Equal(1, fake.Count("layouts"));
        Assert.Equal(DisplayPanelStatus.Ok, panel.Status);
        Assert.Equal([Oval, road], panel.TrackMap!.Tracks.Select(track => track.LayoutId));
        var oval = panel.TrackMap.Tracks[0];
        Assert.Equal((true, 250.0, 4), (oval.Closed, oval.LapLengthMetres, oval.Outline.Count));
        Assert.Equal([("Finish", 0.0, true), ("Pursuit", 125.0, false), ("200 m", 200.0, true)],
            oval.Points.Select(point => (point.Name, point.OffsetMetres, point.Timed)));
        Assert.Equal((false, 200.0), (panel.TrackMap.Tracks[1].Closed, panel.TrackMap.Tracks[1].LapLengthMetres));
    }

    [Fact]
    public async Task TrackMapPanelNamesTheItemOfItsTimesAndShowsWithoutIt()
    {
        SeedLatest();
        fake.Layouts.Add(FakeDependencies.Layout(Oval));
        var content = await Composer().ComposeAsync(Saved(Normalised(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.TrackMap, new(ItemId: FakeDependencies.Item200, RiderValues: [DisplayRiderValue.Time])),
            Panel(1, DisplayPanelKind.TrackMap, new(ItemId: Guid.NewGuid(), RiderValues: [DisplayRiderValue.Time])))))));
        var panels = content.Pages[0].Panels;
        Assert.All(panels, panel => Assert.Equal(DisplayPanelStatus.Ok, panel.Status));
        Assert.All(panels, panel => Assert.Single(panel.TrackMap!.Tracks));
        Assert.NotNull(panels[0].ItemName);
        Assert.Null(panels[1].ItemName);
    }

    [Fact]
    public async Task TrackMapPanelWithoutAnOutlineInUseIsNotConfigured()
    {
        fake.Layouts.AddRange([FakeDependencies.Layout(Oval, inUse: false), FakeDependencies.Layout(Guid.NewGuid(), outline: false)]);
        var panel = await TrackMapPanel();
        Assert.Equal((DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoTrackOutline, null), (panel.Status, panel.Reason, panel.TrackMap));
    }

    [Fact]
    public async Task TrackMapPanelIsUnavailableWhenFacilitiesFails()
    {
        fake.Fail("layouts");
        var panel = await TrackMapPanel();
        Assert.Equal((DisplayPanelStatus.Unavailable, DisplayPanelStatusReason.DependencyFailed), (panel.Status, panel.Reason));
    }

    [Fact]
    public async Task FutureActivityWindowIsZeroWithoutACall()
    {
        var draft = Normalised(Draft(Page(DisplayPageLayout.Single, Panel(0, DisplayPanelKind.Activity, new(Period: new(
            DisplayPeriodKind.FixedWindow, FromUtc: Now.AddDays(3), ToUtc: Now.AddDays(5)))))));
        var panel = (await Composer().ComposeAsync(Saved(draft))).Pages[0].Panels[0];
        Assert.Equal(new DisplayActivityDTO(0, 0, 0, 0, TimeSpan.Zero), panel.Activity);
        Assert.Equal(0, fake.Count("activity"));
    }

    [Fact]
    public async Task PreviewUsesPlaceholdersAndSettingsKeyedCache()
    {
        SeedLatest();
        var draft = AllKinds();
        var composer = Composer();
        var preview = await composer.ComposePreviewAsync(draft);
        Assert.Equal((Guid.Empty, 0L, true), (preview.Id, preview.Version, preview.IsPreview));
        Assert.Equal(DisplayContentComposer.PlaceholderId(1, -1), preview.Pages[1].Id);
        Assert.Equal(Guid.Parse("00000000-0000-0000-0002-000000000003"), preview.Pages[1].Panels[2].Id);
        Assert.Equal(preview.Pages.SelectMany(p => p.Panels).Count() + preview.Pages.Count,
            preview.Pages.Select(p => p.Id).Concat(preview.Pages.SelectMany(p => p.Panels).Select(p => p.Id)).Distinct().Count());
        Assert.DoesNotContain(cache.Reads, r => r.Key.StartsWith("velotime:displays:panel:", StringComparison.Ordinal));
        Assert.Contains(cache.Reads, r => r.Key.StartsWith("velotime:displays:preview-panel:v1:", StringComparison.Ordinal));

        // The same draft shares the cached panels; a settings change is a new key.
        var requests = fake.Count("leaderboard");
        await composer.ComposePreviewAsync(draft);
        Assert.Equal(requests, fake.Count("leaderboard"));
        var changed = draft with
        {
            Pages = [draft.Pages[0] with { Panels = [draft.Pages[0].Panels[0], draft.Pages[0].Panels[1] with { Settings = draft.Pages[0].Panels[1].Settings with { Rows = 3 } }] }, draft.Pages[1]]
        };
        await composer.ComposePreviewAsync(changed);
        Assert.Equal(requests + 1, fake.Count("leaderboard"));
    }

    [Fact]
    public async Task ShowsTheFacilitysActiveNoticesInTheDisplayLanguage()
    {
        var warning = Guid.Parse("0f100000-0000-4000-8000-000000000001");
        var info = Guid.Parse("0f100000-0000-4000-8000-000000000002");
        fake.Notices.Add(FakeDependencies.Notice(info, "info", "Open late", "Åpent lenge", Now.AddHours(-2)));
        fake.Notices.Add(FakeDependencies.Notice(warning, "warning", "Track closed", "Banen stengt", Now.AddHours(-1), Now.AddHours(1)));
        // Starts later, ended, or about another facility: not shown.
        fake.Notices.Add(FakeDependencies.Notice(Guid.NewGuid(), "error", "Later", "Senere", Now.AddHours(2)));
        fake.Notices.Add(FakeDependencies.Notice(Guid.NewGuid(), "error", "Ended", "Slutt", Now.AddHours(-3), Now.AddMinutes(-1)));
        fake.Notices.Add(FakeDependencies.Notice(Guid.NewGuid(), "error", "Elsewhere", "Annet sted", Now.AddHours(-1), facilityId: Guid.NewGuid()));
        var draft = Normalised(Draft()) with { Language = DisplayLanguage.NorwegianBokmal };

        var content = await Composer().ComposeAsync(Saved(draft));

        Assert.Equal([(warning, DisplayNoticeSeverity.Warning, "Banen stengt"), (info, DisplayNoticeSeverity.Info, "Åpent lenge")],
            content.Notices!.Select(n => (n.Id, n.Severity, n.Title)));
        Assert.Equal("Banen stengt tekst", content.Notices![0].Body);
        var query = HttpUtility.ParseQueryString(Assert.Single(fake.Calls("active")).Query);
        Assert.Equal(FakeDependencies.FacilityId.ToString(), query["facilityId"]);

        // A notice that has ended drops off at the next composition without a new read.
        clock.Now = Now.AddHours(1).AddSeconds(1);
        Assert.Equal([info], (await Composer().ComposeAsync(Saved(draft))).Notices!.Select(n => n.Id));
    }

    [Fact]
    public async Task NoticesCanBeSwitchedOffAndFailuresShowNone()
    {
        fake.Notices.Add(FakeDependencies.Notice(Guid.NewGuid(), "warning", "Track closed", "Banen stengt", Now.AddHours(-1)));
        var draft = Normalised(Draft());

        var off = await Composer().ComposeAsync(Saved(draft with { Footer = draft.Footer with { ShowNotices = false } }));
        Assert.Empty(off.Notices!);
        Assert.Equal(0, fake.Count("active"));

        fake.Fail("active");
        var failed = await Composer().ComposeAsync(Saved(draft));
        Assert.Empty(failed.Notices!);
        Assert.All(failed.Pages.SelectMany(p => p.Panels), p => Assert.NotEqual(DisplayPanelStatus.Unavailable, p.Status));
    }

    [Fact]
    public void ETagIgnoresGeneratedAtButNotData()
    {
        var content = new DisplayContentDTO(DisplayId, 1, "s", "n", DisplayTheme.Dark, DisplayLanguage.English, 10, "Europe/Oslo",
            new(FakeDependencies.FacilityId, "Sola"), new(), new(SponsorAssetIds: []), [], Now);
        var etag = DisplayContentETag.Compute(content);
        Assert.Matches("^\"[0-9a-f]{32}\"$", etag);
        Assert.Equal(etag, DisplayContentETag.Compute(content with { GeneratedAtUtc = Now.AddMinutes(1) }));
        Assert.NotEqual(etag, DisplayContentETag.Compute(content with { Version = 2 }));
        Assert.NotEqual(etag, DisplayContentETag.Compute(content with { Facility = new(FakeDependencies.FacilityId, null) }));
        Assert.True(DisplayContentETag.Matches(["\"x\", " + etag], etag));
        Assert.True(DisplayContentETag.Matches(["W/" + etag], etag));
        Assert.True(DisplayContentETag.Matches(["*"], etag));
        Assert.False(DisplayContentETag.Matches(["\"other\""], etag));
        Assert.False(DisplayContentETag.Matches([], etag));
    }
}

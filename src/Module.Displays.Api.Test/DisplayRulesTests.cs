using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.Module.Displays.Api.Test;

public sealed class DisplayRulesTests
{
    internal static DisplayDraftDTO Draft(params DisplayPageDTO[] pages) => new(
        Guid.Parse("8b7c1d8e-0000-4000-8000-000000000001"), "sola-arena", "Sola Arena", true, DisplayTheme.Dark,
        DisplayLanguage.NorwegianBokmal, "Europe/Oslo", 9, 3, 10, new(Title: "Sola Arena"), new(),
        pages.Length == 0 ? [Page(DisplayPageLayout.Single, Panel(0, DisplayPanelKind.Text, new(Text: "Hello")))] : pages);

    internal static DisplayPageDTO Page(DisplayPageLayout layout, params DisplayPanelDTO[] panels) => new(layout, 15, panels);

    internal static DisplayPanelDTO Panel(int slot, DisplayPanelKind kind, DisplayPanelSettingsDTO settings) => new(slot, kind, settings);

    private static IReadOnlyDictionary<string, string[]> Errors(DisplayDraftDTO draft)
    {
        Assert.Null(DisplayRules.Normalize(draft, out var errors));
        return errors;
    }

    [Fact]
    public void ValidDraftNormalisesIdempotently()
    {
        var item = Guid.NewGuid();
        var draft = Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(1, DisplayPanelKind.Leaderboard, new(ItemId: item, Period: new(DisplayPeriodKind.Season, Days: 4), Text: "ignored")),
            Panel(0, DisplayPanelKind.LatestResults, new(ItemId: item, HighlightSeconds: 30))));
        var normalised = DisplayRules.Normalize(draft with { Name = "  Sola  " }, out var errors);
        Assert.Empty(errors);
        Assert.NotNull(normalised);
        Assert.Equal("Sola", normalised.Name);
        var panels = normalised.Pages[0].Panels;
        Assert.Equal([0, 1], panels.Select(p => p.Slot));
        Assert.Equal(20, panels[0].Settings.Rows);
        Assert.Equal([DisplayResultColumn.Time, DisplayResultColumn.Speed], panels[0].Settings.Columns);
        Assert.Equal(10, panels[1].Settings.Rows);
        Assert.Null(panels[1].Settings.Text);
        Assert.Null(panels[1].Settings.Period!.Days);
        Assert.Null(panels[1].Settings.HighlightSeconds);

        var again = DisplayRules.Normalize(normalised, out var second);
        Assert.Empty(second);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(normalised), System.Text.Json.JsonSerializer.Serialize(again));
    }

    [Theory]
    [InlineData("", DisplayRules.Required)]
    [InlineData("Sola", DisplayRules.Invalid)]
    [InlineData("sola_arena", DisplayRules.Invalid)]
    [InlineData("-sola", DisplayRules.Invalid)]
    [InlineData("sola--arena", DisplayRules.Invalid)]
    [InlineData("sola arena", DisplayRules.Invalid)]
    [InlineData("søla", DisplayRules.Invalid)]
    public void SlugMustBeLowercaseLettersDigitsAndHyphens(string slug, string code) =>
        Assert.Equal([code], Errors(Draft() with { Slug = slug })["slug"]);

    [Fact]
    public void SlugLengthIsCapped()
    {
        Assert.Equal([DisplayRules.TooLong], Errors(Draft() with { Slug = new string('a', 65) })["slug"]);
        Assert.NotNull(DisplayRules.Normalize(Draft() with { Slug = new string('a', 64) }, out _));
    }

    [Fact]
    public void DisplayRangesAreValidated()
    {
        var errors = Errors(Draft() with
        {
            FacilityId = Guid.Empty, Name = " ", RefreshSeconds = 4, SeasonStartMonth = 0, SeasonEndMonth = 13,
            TimeZone = "W. Europe Standard Time", Theme = (DisplayTheme)9, Language = (DisplayLanguage)9
        });
        Assert.Equal(["facilityId", "language", "name", "refreshSeconds", "seasonEndMonth", "seasonStartMonth", "theme", "timeZone"],
            errors.Keys.Order());
        Assert.Equal([DisplayRules.OutOfRange], Errors(Draft() with { RefreshSeconds = 121 })["refreshSeconds"]);
        Assert.NotNull(DisplayRules.Normalize(Draft() with { RefreshSeconds = 5 }, out _));
        Assert.NotNull(DisplayRules.Normalize(Draft() with { RefreshSeconds = 120, TimeZone = "UTC" }, out _));
        Assert.Equal([DisplayRules.Invalid], Errors(Draft() with { TimeZone = "Mars/Olympus" })["timeZone"]);
    }

    [Fact]
    public void BarStylesAreValidated()
    {
        var draft = Draft();
        var errors = Errors(draft with
        {
            Header = draft.Header with { Style = (DisplayBarStyle)9 }, Footer = draft.Footer with { Style = (DisplayBarStyle)0 }
        });
        Assert.Equal([DisplayRules.Invalid], errors["header.style"]);
        Assert.Equal([DisplayRules.Invalid], errors["footer.style"]);
        var light = DisplayRules.Normalize(draft with
        {
            Header = draft.Header with { Style = DisplayBarStyle.Light }, Footer = draft.Footer with { Style = DisplayBarStyle.Dark }
        }, out _);
        Assert.Equal(DisplayBarStyle.Light, light!.Header.Style);
        Assert.Equal(DisplayBarStyle.Dark, light.Footer.Style);
        Assert.Equal(DisplayBarStyle.Standard, DisplayRules.Normalize(draft, out _)!.Header.Style);
    }

    [Theory]
    [InlineData(DisplayPageLayout.Single, 1)]
    [InlineData(DisplayPageLayout.TwoColumns, 2)]
    [InlineData(DisplayPageLayout.ThreeColumns, 3)]
    [InlineData(DisplayPageLayout.Grid2x2, 4)]
    public void PageLayoutBoundsPanelSlots(DisplayPageLayout layout, int slots)
    {
        DisplayPanelDTO Text(int slot) => Panel(slot, DisplayPanelKind.Text, new(Text: "x"));
        Assert.NotNull(DisplayRules.Normalize(Draft(Page(layout, Enumerable.Range(0, slots).Select(Text).ToArray())), out _));
        Assert.Equal([DisplayRules.TooMany], Errors(Draft(Page(layout, Enumerable.Range(0, slots + 1).Select(Text).ToArray())))["pages[0].panels"]);
        Assert.Equal([DisplayRules.OutOfRange], Errors(Draft(Page(layout, Text(slots))))["pages[0].panels[0].slot"]);
        if (slots > 1) Assert.Equal([DisplayRules.Duplicate], Errors(Draft(Page(layout, Text(0), Text(0))))["pages[0].panels[1].slot"]);
        Assert.Equal([DisplayRules.Required], Errors(Draft(Page(layout)))["pages[0].panels"]);
    }

    [Fact]
    public void PageRulesAreValidated()
    {
        var text = Panel(0, DisplayPanelKind.Text, new(Text: "x"));
        Assert.Equal([DisplayRules.OutOfRange], Errors(Draft(Page(DisplayPageLayout.Single, text) with { DurationSeconds = 4 }))["pages[0].durationSeconds"]);
        Assert.Equal([DisplayRules.OutOfRange], Errors(Draft(Page(DisplayPageLayout.Single, text) with { DurationSeconds = 301 }))["pages[0].durationSeconds"]);
        Assert.Equal([DisplayRules.TooMany], Errors(Draft(Enumerable.Repeat(Page(DisplayPageLayout.Single, text), 21).ToArray()))["pages"]);
        var id = Guid.NewGuid();
        Assert.Equal([DisplayRules.Duplicate], Errors(Draft(Page(DisplayPageLayout.Single, text) with { Id = id },
            Page(DisplayPageLayout.Single, text) with { Id = id }))["pages[1].id"]);
        Assert.NotNull(DisplayRules.Normalize(Draft() with { Pages = [] }, out _));
    }

    public static TheoryData<DisplayPanelKind, DisplayPanelSettingsDTO, string, string> InvalidSettings => new()
    {
        { DisplayPanelKind.LatestResults, new(), "itemId", DisplayRules.Required },
        { DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), Rows: 4), "rows", DisplayRules.OutOfRange },
        { DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), Rows: 41), "rows", DisplayRules.OutOfRange },
        { DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), Columns: []), "columns", DisplayRules.Required },
        { DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), Columns: [DisplayResultColumn.Time, DisplayResultColumn.Time]), "columns", DisplayRules.Duplicate },
        { DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), HighlightSeconds: 3601), "highlightSeconds", DisplayRules.OutOfRange },
        { DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), Threshold: new(DisplayThresholdDirection.Better, 0)), "threshold.seconds", DisplayRules.OutOfRange },
        { DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), Threshold: new(DisplayThresholdDirection.Better, 0.0004)), "threshold.seconds", DisplayRules.OutOfRange },
        { DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), Threshold: new(DisplayThresholdDirection.Worse, 86_401)), "threshold.seconds", DisplayRules.OutOfRange },
        { DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), Threshold: new(DisplayThresholdDirection.Better, double.NaN)), "threshold.seconds", DisplayRules.Invalid },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.AllTime), Threshold: new((DisplayThresholdDirection)9, 12)), "threshold.direction", DisplayRules.Invalid },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid()), "period", DisplayRules.Required },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.AllTime), Rows: 2), "rows", DisplayRules.OutOfRange },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.AllTime), Rows: 26), "rows", DisplayRules.OutOfRange },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.AllTime), Columns: [DisplayResultColumn.Split]), "columns", DisplayRules.NotAllowed },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.AllTime), Columns: [DisplayResultColumn.Time, DisplayResultColumn.DayBest]), "columns", DisplayRules.NotAllowed },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.AllTime), Columns: [DisplayResultColumn.LapsToday]), "columns", DisplayRules.NotAllowed },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.LastNDays)), "period.days", DisplayRules.Required },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.LastNDays, Days: 0)), "period.days", DisplayRules.OutOfRange },
        { DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.LastNDays, Days: 367)), "period.days", DisplayRules.OutOfRange },
        { DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.FixedWindow, ToUtc: DateTimeOffset.UtcNow)), "period.fromUtc", DisplayRules.Required },
        { DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.FixedWindow, FromUtc: DateTimeOffset.UtcNow, ToUtc: DateTimeOffset.UtcNow.AddDays(-1))), "period.toUtc", DisplayRules.EndBeforeStart },
        { DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.AllTime), Rows: 49), "rows", DisplayRules.OutOfRange },
        { DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.AllTime), ColumnCount: 4), "columnCount", DisplayRules.OutOfRange },
        { DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.AllTime), ColumnCount: 0), "columnCount", DisplayRules.OutOfRange },
        { DisplayPanelKind.Activity, new(), "period", DisplayRules.Required },
        { DisplayPanelKind.Text, new(Text: " "), "text", DisplayRules.Required },
        { DisplayPanelKind.Text, new(Text: new string('x', 1001)), "text", DisplayRules.TooLong },
        { DisplayPanelKind.Image, new(), "assetId", DisplayRules.Required },
    };

    [Theory]
    [MemberData(nameof(InvalidSettings))]
    public void PanelSettingsAreValidatedPerKind(DisplayPanelKind kind, DisplayPanelSettingsDTO settings, string field, string code) =>
        Assert.Equal([code], Errors(Draft(Page(DisplayPageLayout.Single, Panel(0, kind, settings))))[$"pages[0].panels[0].settings.{field}"]);

    [Fact]
    public void ThresholdsApplyToResultPanelsOnly()
    {
        var item = Guid.NewGuid();
        var better = new DisplayThresholdDTO(DisplayThresholdDirection.Better, 11.99951);
        var draft = DisplayRules.Normalize(Draft(Page(DisplayPageLayout.Grid2x2,
            Panel(0, DisplayPanelKind.LatestResults, new(ItemId: item, Threshold: better)),
            Panel(1, DisplayPanelKind.Leaderboard, new(ItemId: item, Period: new(DisplayPeriodKind.Today),
                Threshold: new(DisplayThresholdDirection.Worse, 15))),
            Panel(2, DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.Today), Threshold: better)),
            Panel(3, DisplayPanelKind.Text, new(Text: "Hi", Threshold: better)))), out var errors);
        Assert.Empty(errors);
        var panels = draft!.Pages[0].Panels;
        // Seconds keep millisecond precision.
        Assert.Equal(new DisplayThresholdDTO(DisplayThresholdDirection.Better, 12), panels[0].Settings.Threshold);
        Assert.Equal(new DisplayThresholdDTO(DisplayThresholdDirection.Worse, 15), panels[1].Settings.Threshold);
        Assert.Null(panels[2].Settings.Threshold);
        Assert.Null(panels[3].Settings.Threshold);
        Assert.Contains("\"threshold\":{\"direction\":\"better\",\"seconds\":12}",
            System.Text.Json.JsonSerializer.Serialize(panels[0].Settings, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void RiderValuesBelongToTheTrackMapAndTheirTimeNeedsAnItem()
    {
        var item = Guid.NewGuid();
        var draft = DisplayRules.Normalize(Draft(Page(DisplayPageLayout.Grid2x2,
            Panel(0, DisplayPanelKind.TrackMap, new(ItemId: item, RiderValues: [DisplayRiderValue.Speed, DisplayRiderValue.Time])),
            Panel(1, DisplayPanelKind.TrackMap, new(ItemId: item, RiderValues: [DisplayRiderValue.Laps])),
            Panel(2, DisplayPanelKind.TrackMap, new(ItemId: item, RiderValues: [])),
            Panel(3, DisplayPanelKind.Activity, new(Period: new(DisplayPeriodKind.Today), RiderValues: [DisplayRiderValue.Speed])))), out var errors);
        Assert.Empty(errors);
        var settings = draft!.Pages[0].Panels.Select(panel => panel.Settings).ToArray();
        Assert.Equal([item, null, null, null], settings.Select(s => s.ItemId));
        Assert.Equal([DisplayRiderValue.Speed, DisplayRiderValue.Time], settings[0].RiderValues);
        Assert.Equal([DisplayRiderValue.Laps], settings[1].RiderValues);
        Assert.Null(settings[2].RiderValues);
        Assert.Null(settings[3].RiderValues);

        DisplayRules.Normalize(Draft(Page(DisplayPageLayout.ThreeColumns,
            Panel(0, DisplayPanelKind.TrackMap, new(RiderValues: [DisplayRiderValue.Time])),
            Panel(1, DisplayPanelKind.TrackMap, new(RiderValues: [DisplayRiderValue.Laps, DisplayRiderValue.Laps])),
            Panel(2, DisplayPanelKind.TrackMap, new(RiderValues: [(DisplayRiderValue)9])))), out errors);
        Assert.Equal(["pages[0].panels[0].settings.itemId", "pages[0].panels[1].settings.riderValues", "pages[0].panels[2].settings.riderValues"],
            errors.Keys.Order());
    }

    [Fact]
    public void ChallengePanelNeedsAChallengeAndStartsAsARanking()
    {
        var id = Guid.NewGuid();
        var draft = DisplayRules.Normalize(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.Challenge, new(ChallengeId: id, Measure: DisplayLapMeasure.Distance, Period: new(DisplayPeriodKind.Today))),
            Panel(1, DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.Today), ChallengeId: id, ChallengeView: DisplayChallengeView.Goals)))), out var errors);
        Assert.Empty(errors);
        Assert.Equal(new DisplayPanelSettingsDTO(Rows: 10, ColumnCount: 1, ChallengeId: id, ChallengeView: DisplayChallengeView.Ranking), draft!.Pages[0].Panels[0].Settings);
        Assert.Equal((null, null), (draft.Pages[0].Panels[1].Settings.ChallengeId, draft.Pages[0].Panels[1].Settings.ChallengeView));

        draft = DisplayRules.Normalize(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.Challenge, new(ChallengeId: id, ChallengeTeams: true)),
            Panel(1, DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.Today), ChallengeTeams: true)))), out _);
        Assert.Equal((true, null), (draft!.Pages[0].Panels[0].Settings.ChallengeTeams, draft.Pages[0].Panels[1].Settings.ChallengeTeams));

        DisplayRules.Normalize(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.Challenge, new()),
            Panel(1, DisplayPanelKind.Challenge, new(ChallengeId: id, Rows: 2, ColumnCount: 4, ChallengeView: (DisplayChallengeView)9)))), out errors);
        Assert.Equal(["pages[0].panels[0].settings.challengeId", "pages[0].panels[1].settings.challengeView", "pages[0].panels[1].settings.columnCount",
            "pages[0].panels[1].settings.rows"], errors.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void HideTitleAppliesToEveryKindAndFalseIsDropped()
    {
        var draft = DisplayRules.Normalize(Draft(Page(DisplayPageLayout.Grid2x2,
            Panel(0, DisplayPanelKind.Text, new(Text: "Hi", HideTitle: true)),
            Panel(1, DisplayPanelKind.Image, new(AssetId: Guid.NewGuid(), HideTitle: true)),
            Panel(2, DisplayPanelKind.Activity, new(Period: new(DisplayPeriodKind.Today), HideTitle: false)),
            Panel(3, DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid())))), out var errors);
        Assert.Empty(errors);
        Assert.Equal([true, true, null, null], draft!.Pages[0].Panels.Select(p => p.Settings.HideTitle));
    }

    [Fact]
    public void ExcludeDernyPacedIsKeptOnlyOnResultPanelsAndFalseIsDropped()
    {
        var draft = DisplayRules.Normalize(Draft(Page(DisplayPageLayout.Grid2x2,
            Panel(0, DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), ExcludeDernyPaced: true)),
            Panel(1, DisplayPanelKind.Leaderboard, new(ItemId: Guid.NewGuid(), Period: new(DisplayPeriodKind.Today), ExcludeDernyPaced: true)),
            Panel(2, DisplayPanelKind.LatestResults, new(ItemId: Guid.NewGuid(), ExcludeDernyPaced: false)),
            Panel(3, DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.Today), ExcludeDernyPaced: true)))), out var errors);
        Assert.Empty(errors);
        Assert.Equal([true, true, null, null], draft!.Pages[0].Panels.Select(p => p.Settings.ExcludeDernyPaced));
    }

    [Fact]
    public void LapTotalsAndImageDefaultsApply()
    {
        var asset = Guid.NewGuid();
        var draft = DisplayRules.Normalize(Draft(Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.FixedWindow,
                FromUtc: new DateTimeOffset(2025, 12, 24, 0, 0, 0, TimeSpan.FromHours(1)),
                ToUtc: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(1))), ItemId: Guid.NewGuid())),
            Panel(1, DisplayPanelKind.Image, new(AssetId: asset)))), out var errors);
        Assert.Empty(errors);
        var lap = draft!.Pages[0].Panels[0].Settings;
        Assert.Equal((24, 1, DisplayLapMeasure.Laps), (lap.Rows!.Value, lap.ColumnCount!.Value, lap.Measure!.Value));
        Assert.Null(lap.ItemId);
        Assert.Null(lap.Period!.Days);
        Assert.Equal(TimeSpan.Zero, lap.Period.FromUtc!.Value.Offset);
        Assert.Equal(new DateTimeOffset(2025, 12, 23, 23, 0, 0, TimeSpan.Zero), lap.Period.FromUtc);
        var image = draft.Pages[0].Panels[1].Settings;
        Assert.Equal((asset, DisplayImageFit.Fit), (image.AssetId!.Value, image.Fit!.Value));
        Assert.Equal([asset], DisplayRules.AssetIds(draft));
    }

    [Fact]
    public void HeaderAndFooterAreValidated()
    {
        var errors = Errors(Draft() with
        {
            Header = new(Title: new string('x', 101), Subtitle: new string('x', 201), LeftAssetId: Guid.Empty),
            Footer = new(Text: new string('x', 201), SponsorAssetIds: Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray())
        });
        Assert.Equal(["footer.sponsorAssetIds", "footer.text", "header.leftAssetId", "header.subtitle", "header.title"], errors.Keys.Order());
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        var draft = DisplayRules.Normalize(Draft() with { Header = new(Title: "  "), Footer = new(SponsorAssetIds: ids) }, out _);
        Assert.Null(draft!.Header.Title);
        Assert.Equal(ids, DisplayRules.AssetIds(draft));
    }
}

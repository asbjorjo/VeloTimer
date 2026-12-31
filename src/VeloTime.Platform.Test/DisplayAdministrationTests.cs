using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Client;
using VeloTime.WebUI.Mud.Client.Components.Displays;
using VeloTime.WebUI.Mud.Client.Pages.Admin;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.TestSupport;
using VeloTime.WebUI.Mud.Displays;
using VeloTime.WebUI.Mud.Endpoints;
using Stats = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Platform.Test;

/// <summary>Info-screen admin (docs/info-screens-plan.md phase 4): policy, list, editor, preview, images and the BFF.</summary>
public sealed class DisplayAdministrationTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Policy gating

    [Theory]
    [InlineData(AccessPermissions.DisplaysManage, AccessObjectTypes.Platform, true)]
    [InlineData(AccessClaims.PlatformAdministratorValue, AccessObjectTypes.Platform, true)]
    [InlineData(AccessPermissions.StatisticsDefinitionsManage, AccessObjectTypes.Platform, false)]
    [InlineData(AccessPermissions.NotificationsManage, AccessObjectTypes.Platform, false)]
    // Displays.Admin is an entry gate: a facility display admin opens it, and each display is then checked by facility.
    [InlineData(AccessPermissions.DisplaysManage, AccessObjectTypes.Facility, true)]
    [InlineData(AccessPermissions.TimingView, AccessObjectTypes.Facility, false)]
    public async Task DisplaysPolicyOpensForTheDisplaysPermissionAnywhereOrPlatformAdmin(string permission, string objectType, bool allowed)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore(AdministrationPolicies.Configure);
        await using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var snapshot = permission == AccessClaims.PlatformAdministratorValue
            ? new AccessSnapshotDTO { PlatformAdministrator = true }
            : new AccessSnapshotDTO { Permissions = [new AccessPermissionEntry(permission, objectType, objectType == AccessObjectTypes.Platform ? null : Guid.NewGuid())] };
        var user = new ClaimsPrincipal(new ClaimsIdentity(AccessClaims.ToClaims(snapshot), "test"));

        Assert.Equal(allowed, (await authorization.AuthorizeAsync(user, AdministrationPolicies.Displays)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity()), AdministrationPolicies.Displays)).Succeeded);
        // The WebAssembly policy mirrors the API's, by name and permission.
        Assert.Equal(AccessPolicies.Displays, AdministrationPolicies.Displays);
        Assert.Equal([AccessPermissions.DisplaysManage], AccessPolicies.Find(AdministrationPolicies.Displays)!.Permissions);
    }

    [Fact]
    public void AdminPagesRequireTheDisplaysPolicyAndTheRailLinksThem()
    {
        foreach (var page in new[] { typeof(DisplaysList), typeof(DisplayEditor) })
            Assert.Equal(AdministrationPolicies.Displays, Assert.Single(page.GetCustomAttributes<AuthorizeAttribute>()).Policy);
        Assert.Equal("/admin/displays", Assert.Single(typeof(DisplaysList).GetCustomAttributes<RouteAttribute>()).Template);
        Assert.Equal("/admin/displays/{DisplayId:guid}", Assert.Single(typeof(DisplayEditor).GetCustomAttributes<RouteAttribute>()).Template);
        var nav = File.ReadAllText(Path.Combine(Repository(), "src", "WebUI.Mud.Client", "Layout", "NavMenu.razor"));
        Assert.Contains("access.Satisfies(AdministrationPolicies.Displays)", nav);
        Assert.Contains("Href=\"admin/displays\"", nav);
    }

    // List

    [Fact]
    public async Task ListShowsNameSlugFacilityStatusAndLastSeen()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = new PageHarness<DisplaysList>(api);
        await test.Run(() =>
        {
            var html = test.Html;
            Assert.Contains("Info screens", html);
            Assert.Contains("Sola Arena lobby", html);
            Assert.Contains("Jule 200 challenge", html);
            Assert.Contains(">lobby</code>", html);
            Assert.Contains(">jule-200</code>", html);
            Assert.Contains("Harness Arena", html);
            Assert.Contains("data-state=\"enabled\"", html);
            Assert.Contains("data-state=\"online\"", html);
            Assert.Contains("Never seen", html);
            Assert.DoesNotContain(FakeDisplaysAdministration.LobbyId.ToString(), html.Replace("/admin/displays/" + FakeDisplaysAdministration.LobbyId, ""));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ListFiltersByTextAndFacilityAndCreatesWithASlugFromTheName()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = new PageHarness<DisplaysList>(api);
        await test.Run(async () =>
        {
            test.Set("_search", "jule");
            Assert.Equal(["Jule 200 challenge"], test.Get<IEnumerable<DisplaySummaryDTO>>("Visible").Select(d => d.Name));
            test.Set("_search", "");
            test.Set("_facility", (Guid?)Guid.NewGuid());
            Assert.Empty(test.Get<IEnumerable<DisplaySummaryDTO>>("Visible"));
            test.Set("_facility", (Guid?)null);

            await test.Invoke("New");
            await test.Invoke("NameChanged", "Kafé skjerm");
            Assert.Equal("kafe-skjerm", test.Get<string>("_slug"));
            await test.Invoke("Submit");
            Assert.Null(test.Get<string>("_formError"));
            Assert.Contains((await api.ListAsync(null, default)), d => d.Slug == "kafe-skjerm" && !d.IsEnabled);
            Assert.EndsWith("/admin/displays/" + (await api.ListAsync(null, default)).Single(d => d.Slug == "kafe-skjerm").Id, test.Navigation.Uri);
        });
    }

    [Fact]
    public async Task DuplicateStartsDisabledAndSlugTakenShowsAtTheField()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = new PageHarness<DisplaysList>(api);
        await test.Run(async () =>
        {
            var lobby = (await api.ListAsync(null, default)).Single(d => d.Slug == "lobby");
            await test.Invoke("StartDuplicate", lobby);
            Assert.Equal("lobby-copy", test.Get<string>("_slug"));
            Assert.Equal("Sola Arena lobby (copy)", test.Get<string>("_name"));
            await test.Render();
            Assert.Contains("starts turned off", WebUtility.HtmlDecode(test.Html));

            test.Set("_slug", "jule-200");
            await test.Invoke("Submit");
            Assert.Equal("Another screen already uses this address.", test.Get<string?>("Err", "slug"));

            test.Set("_slug", "lobby-copy");
            await test.Invoke("Submit");
            var copy = (await api.ListAsync(null, default)).Single(d => d.Slug == "lobby-copy");
            Assert.False(copy.IsEnabled);
            Assert.Equal(lobby.PageCount, copy.PageCount);
        });
    }

    // Preview

    [Fact]
    public async Task PreviewPostsTheDraftAndSizesTheFrameToThePreset()
    {
        var api = new FakeDisplaysAdministration();
        var draft = FakeDisplaysAdministration.Lobby();
        await using var test = new PageHarness<DisplayPreviewPane>(api, new()
        {
            [nameof(DisplayPreviewPane.Draft)] = draft,
            [nameof(DisplayPreviewPane.Signature)] = "one",
            [nameof(DisplayPreviewPane.ScreenSlug)] = "lobby",
            [nameof(DisplayPreviewPane.ScreenEnabled)] = true
        });
        await test.Run(async () =>
        {
            // Static prerendering asks nothing; the interactive render (or Refresh) composes.
            Assert.Empty(api.Previews);
            await test.Invoke("RefreshAsync");
            Assert.Same(draft, Assert.Single(api.Previews));
            await test.Render();
            var html = test.Html;
            Assert.Contains("class=\"vt-display-preview\" style=\"--vt-display-aspect: 1920 / 1080\"", html);
            Assert.Contains("data-display-frame", html);
            Assert.Contains("Page 1 of 2", html);
            Assert.Contains("href=\"/d/lobby\"", html);

            await test.Invoke("Step", 1);
            await test.Render();
            Assert.Contains("Page 2 of 2", test.Html);
            Assert.Contains("data-page=\"1\"", test.Html);
            await test.Invoke("Step", 1);
            await test.Render();
            Assert.Contains("Page 1 of 2", test.Html);

            foreach (var (preset, aspect) in new[] { ("1080x1920", "1080 / 1920"), ("3840x2160", "3840 / 2160"), ("1366x768", "1366 / 768"), ("1024x768", "1024 / 768") })
            {
                await test.Invoke("SelectPreset", preset);
                await test.Render();
                Assert.Contains($"style=\"--vt-display-aspect: {aspect}\"", test.Html);
            }
            Assert.Contains("vt-display-preview-stage-portrait", await Rendered(test, "1080x1920"));

            await test.Invoke("SelectPreset", DisplayPreviewPreset.CustomKey);
            test.Set("_customWidth", 50);
            test.Set("_customHeight", 900);
            await test.Render();
            Assert.Contains("style=\"--vt-display-aspect: 100 / 900\"", test.Html);
            // Only the aspect custom property is inline.
            Assert.Equal(1, CountOf(test.Html, "style=\"--vt-display-aspect"));
            Assert.Equal(1, CountOf(test.Html[test.Html.IndexOf("vt-display-preview-stage", StringComparison.Ordinal)..], "style="));
        });
    }

    [Fact]
    public async Task PreviewKeepsTheLastContentWhenTheDraftIsInvalidOrThePreviewFails()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = new PageHarness<DisplayPreviewPane>(api, new()
        {
            [nameof(DisplayPreviewPane.Draft)] = FakeDisplaysAdministration.Lobby(),
            [nameof(DisplayPreviewPane.Signature)] = "one"
        });
        await test.Run(async () =>
        {
            await test.Invoke("RefreshAsync");
            api.FailNext[nameof(IDisplaysAdministrationService.PreviewAsync)] = new DisplayUiException(503, DisplayErrorCodes.DependencyUnavailable);
            await test.Invoke("RefreshAsync");
            await test.Render();
            Assert.Contains("data-display-frame", test.Html);
            Assert.Contains("The facility could not be checked right now", test.Html);
            Assert.DoesNotContain("href=\"/d/", test.Html);
        });
    }

    [Fact]
    public void PresetsMatchThePlan()
    {
        Assert.Equal(["1920x1080", "1280x720", "1366x768", "3840x2160", "1080x1920", "1024x768"], DisplayPreviewPreset.All.Select(p => p.Key));
        Assert.Equal("1920 / 1080", DisplayPreviewPreset.Default.Aspect);
        Assert.True(DisplayPreviewPreset.Find("1080x1920")!.IsPortrait);
    }

    // Editor

    [Fact]
    public async Task EditorRendersEveryTabFromTheSavedDisplay()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = Editor(api);
        await test.Run(async () =>
        {
            foreach (var (tab, expected) in new[] { (0, "Refresh every (seconds)"), (1, "Show the VeloTime mark"), (2, "Best laps today"), (3, "Jule 200 poster") })
            {
                test.Set("_tab", tab);
                await test.Render();
                Assert.Contains(expected, WebUtility.HtmlDecode(test.Html));
            }
            Assert.False(test.Get<bool>("Dirty"));
            Assert.NotNull(test.Get<DisplayDraftDTO?>("_previewDraft"));
        });
    }

    [Fact]
    public async Task ChallengePanelsChooseAmongTheChallengesThatCountTheScreensFacility()
    {
        await using var test = Editor(new FakeDisplaysAdministration());
        await test.Run(async () =>
        {
            Assert.Equal(7, test.Get<IReadOnlyList<VeloTime.Module.Challenges.Interface.RiderChallengeDTO>>("ChallengeChoices").Count);
            var draft = test.Get<DisplayEditorDraft>("_draft");
            var page = draft.Pages[0];
            await test.Invoke("EditPanel", page, page.Panels[0]);
            var panel = test.Get<DisplayPanelDraft>("_panel");
            panel.Kind = DisplayPanelKind.Challenge;
            await test.Invoke("ApplyPanel");
            Assert.Equal(["settings.challengeId"], test.Get<IReadOnlyDictionary<string, string[]>>("_panelErrors").Keys);
            panel.ChallengeId = FakeChallenges.RunningId;
            panel.Title = null;
            await test.Invoke("ApplyPanel");
            test.Set("_tab", 2);
            await test.Render();
            Assert.Contains("Christmas laps", test.Html);

            // Teams can be ranked where there are some, and the choice does not follow to a challenge without.
            await test.Invoke("ChallengeChanged", panel, (Guid?)FakeChallenges.TeamsRunningId);
            Assert.False(panel.ChallengeTeams);
            panel.ChallengeTeams = true;
            await test.Invoke("ChallengeChanged", panel, (Guid?)FakeChallenges.TeamsUpcomingId);
            Assert.True(panel.ChallengeTeams);
            await test.Invoke("ChallengeChanged", panel, (Guid?)FakeChallenges.RunningId);
            Assert.False(panel.ChallengeTeams);

            // A cancelled challenge keeps its name on the panel and cannot be chosen.
            var challenges = test.Get<List<VeloTime.Module.Challenges.Interface.RiderChallengeDTO>>("_challenges");
            var index = challenges.FindIndex(c => c.Id == FakeChallenges.RunningId);
            challenges[index] = challenges[index] with { State = VeloTime.Module.Challenges.Interface.ChallengeState.Cancelled };
            await test.Render();
            Assert.Contains("Christmas laps", test.Html);
            Assert.DoesNotContain(test.Get<IReadOnlyList<VeloTime.Module.Challenges.Interface.RiderChallengeDTO>>("ChallengeChoices"), c => c.Id == FakeChallenges.RunningId);

            draft.FacilityId = Guid.NewGuid();
            Assert.Empty(test.Get<IReadOnlyList<VeloTime.Module.Challenges.Interface.RiderChallengeDTO>>("ChallengeChoices"));
        });
    }

    [Fact]
    public async Task GeneralTabShowsTheBasicScreenAddressWithCopyAndOpen()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = Editor(api);
        await test.Run(async () =>
        {
            test.Set("_tab", 0);
            await test.Render();
            var html = WebUtility.HtmlDecode(test.Html);
            Assert.Contains("Basic screen (no JavaScript)", html);
            Assert.Contains(">http://localhost/d/lobby/b</code>", html);
            Assert.Contains("href=\"/d/lobby/b\"", html);
            Assert.Contains("Open basic screen", html);
            Assert.Contains("aria-label=\"Copy basic screen address\"", html);
            Assert.Contains("For kiosk browsers that do not run JavaScript", html);
        });
    }

    [Fact]
    public async Task SaveSendsTheVersionAndAConflictOffersReloadOrKeep()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = Editor(api);
        await test.Run(async () =>
        {
            var draft = test.Get<DisplayEditorDraft>("_draft");
            draft.Name = "Lobby, renamed";
            await test.Invoke("Changed");
            Assert.True(test.Get<bool>("Dirty"));

            api.SaveElsewhere(FakeDisplaysAdministration.LobbyId, d => d with { Header = d.Header with { Subtitle = null } });
            await test.Invoke("Save");
            Assert.Equal(3, Assert.Single(api.Updates).ExpectedVersion);
            Assert.True(test.Get<bool>("_conflict"));
            await test.Render();
            Assert.Contains("Someone else saved this screen", test.Html);
            Assert.Contains("Reload their version", test.Html);

            await test.Invoke("KeepMine");
            Assert.Equal(4, api.Updates[^1].ExpectedVersion);
            Assert.False(test.Get<bool>("_conflict"));
            Assert.Equal("Lobby, renamed", (await api.GetAsync(FakeDisplaysAdministration.LobbyId, default)).Display.Name);
            Assert.False(test.Get<bool>("Dirty"));

            test.Get<DisplayEditorDraft>("_draft").Name = "Mine again";
            await test.Invoke("Changed");
            api.SaveElsewhere(FakeDisplaysAdministration.LobbyId, d => d with { Name = "Theirs" });
            await test.Invoke("Save");
            Assert.True(test.Get<bool>("_conflict"));
            await test.Invoke("LoadTheirs");
            Assert.Equal("Theirs", test.Get<DisplayEditorDraft>("_draft").Name);
            Assert.False(test.Get<bool>("Dirty"));
        });
    }

    [Fact]
    public async Task ApiValidationErrorsShowAtTheFieldsAndInTheSummary()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = Editor(api);
        await test.Run(async () =>
        {
            test.Get<DisplayEditorDraft>("_draft").Slug = "jule-200";
            await test.Invoke("Changed");
            await test.Invoke("Save");
            Assert.Equal([DisplayRules.Taken], test.Get<IReadOnlyDictionary<string, string[]>>("_fieldErrors")["slug"]);
            await test.Render();
            var html = WebUtility.HtmlDecode(test.Html);
            Assert.Contains("Some fields need attention.", html);
            Assert.Contains("Another screen already uses this address.", html);
            Assert.Equal(0, test.Get<int>("_tab"));

            // Local rules catch panel errors before the request, and the summary names the page and slot.
            var draft = test.Get<DisplayEditorDraft>("_draft");
            draft.Slug = "lobby";
            draft.Pages[0].Panels[0].Rows = 99;
            await test.Invoke("Changed");
            var updates = api.Updates.Count;
            await test.Invoke("Save");
            Assert.Equal(updates, api.Updates.Count);
            Assert.Contains("pages[0].panels[0].settings.rows", test.Get<IReadOnlyDictionary<string, string[]>>("_fieldErrors").Keys);
            Assert.Equal(2, test.Get<int>("_tab"));
            await test.Render();
            Assert.Contains("Pages · page 1, slot 1", WebUtility.HtmlDecode(test.Html));
        });
    }

    [Fact]
    public async Task PanelDrawerAppliesOnlyValidSettingsAndPagesMove()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = Editor(api);
        await test.Run(async () =>
        {
            var draft = test.Get<DisplayEditorDraft>("_draft");
            var page = draft.Pages[0];
            await test.Invoke("EditPanel", page, page.Panels[1]);
            var panel = test.Get<DisplayPanelDraft>("_panel");
            panel.PeriodKind = DisplayPeriodKind.FixedWindow;
            panel.FromDate = new DateTime(2026, 12, 31);
            panel.ToDate = new DateTime(2026, 12, 24);
            await test.Invoke("ApplyPanel");
            Assert.NotNull(test.Get<DisplayPanelDraft?>("_panel"));
            Assert.Contains("settings.period.toUtc", test.Get<IReadOnlyDictionary<string, string[]>>("_panelErrors").Keys);
            Assert.Equal(DisplayPeriodKind.Today, page.Panels[1].PeriodKind);

            panel.FromDate = new DateTime(2026, 12, 24);
            panel.ToDate = new DateTime(2026, 12, 31);
            await test.Invoke("ApplyPanel");
            Assert.Null(test.Get<DisplayPanelDraft?>("_panel"));
            var period = draft.ToDto().Pages[0].Panels[1].Settings.Period!;
            // Whole local days in Europe/Oslo, end inclusive in the editor and exclusive on the wire.
            Assert.Equal(new DateTimeOffset(2026, 12, 23, 23, 0, 0, TimeSpan.Zero), period.FromUtc);
            Assert.Equal(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero), period.ToUtc);

            var first = draft.Pages[0];
            await test.Invoke("MovePage", 0, 1);
            Assert.Same(first, draft.Pages[1]);
            Assert.True(test.Get<bool>("Dirty"));
        });
    }

    [Fact]
    public void DraftRoundTripsAndKeepsIds()
    {
        var saved = FakeDisplaysAdministration.Compose(FakeDisplaysAdministration.Lobby());
        var dto = FakeDisplaysAdministration.Lobby();
        var draft = DisplayEditorDraft.From(dto);
        Assert.Equal(JsonSerializer.Serialize(DisplayRules.Normalize(dto, out _), Json), JsonSerializer.Serialize(DisplayRules.Normalize(draft.ToDto(), out _), Json));
        Assert.Equal(draft.Signature, DisplayEditorDraft.From(draft.ToDto()).Signature);
        Assert.Equal("sola-arena-lobby", DisplayEditorDraft.SlugFrom("  Sola Arena — lobby! "));
        Assert.Equal("aerogel-ost", DisplayEditorDraft.SlugFrom("Ærogel Øst"));
        Assert.True(saved.IsPreview);
    }

    [Fact]
    public void DraftRoundTripsThresholdsForResultPanelsOnly()
    {
        var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
        var item = Guid.NewGuid();
        var panel = DisplayPanelDraft.From(new(0, DisplayPanelKind.Leaderboard, new(ItemId: item, Period: new(DisplayPeriodKind.Today),
            Threshold: new(DisplayThresholdDirection.Better, 12))), oslo);
        Assert.True(panel.HasThreshold);
        Assert.Equal((DisplayThresholdDirection.Better, 12d), (panel.ThresholdDirection!.Value, panel.ThresholdSeconds!.Value));
        Assert.Equal(new DisplayThresholdDTO(DisplayThresholdDirection.Better, 12), panel.ToDto(oslo).Settings.Threshold);

        // Off sends no threshold; a direction without seconds is sent so the API flags the seconds field.
        panel.ThresholdDirection = null;
        Assert.Null(panel.ToDto(oslo).Settings.Threshold);
        panel.ThresholdDirection = DisplayThresholdDirection.Worse;
        panel.ThresholdSeconds = null;
        Assert.Equal(new DisplayThresholdDTO(DisplayThresholdDirection.Worse, 0), panel.ToDto(oslo).Settings.Threshold);

        panel.Kind = DisplayPanelKind.LapTotals;
        Assert.False(panel.HasThreshold);
        Assert.Null(panel.ToDto(oslo).Settings.Threshold);
    }

    [Fact]
    public void DraftRoundTripsHideTitleForEveryKind()
    {
        var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
        var panel = DisplayPanelDraft.From(new(0, DisplayPanelKind.Image, new(AssetId: Guid.NewGuid(), HideTitle: true)), oslo);
        Assert.True(panel.HideTitle);
        Assert.True(panel.ToDto(oslo).Settings.HideTitle);
        panel.Kind = DisplayPanelKind.Text;
        Assert.True(panel.ToDto(oslo).Settings.HideTitle);
        panel.HideTitle = false;
        Assert.Null(panel.ToDto(oslo).Settings.HideTitle);
        Assert.False(DisplayPanelDraft.From(new(0, DisplayPanelKind.Text, new(Text: "Hi")), oslo).HideTitle);
    }

    [Fact]
    public void DraftRoundTripsRiderValuesAndSendsAnItemOnlyForTheirTimes()
    {
        var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
        var item = Guid.NewGuid();
        var panel = DisplayPanelDraft.From(new(0, DisplayPanelKind.TrackMap, new(ItemId: item, RiderValues: [DisplayRiderValue.Time])), oslo);
        Assert.True(panel.HasItem);
        var copy = panel.Copy();
        copy.Toggle(DisplayRiderValue.Speed, true);
        Assert.Equal([DisplayRiderValue.Time], panel.RiderValues);
        var saved = copy.ToDto(oslo).Settings;
        Assert.Equal([DisplayRiderValue.Speed, DisplayRiderValue.Time], saved.RiderValues);
        Assert.Equal(item, saved.ItemId);
        copy.Toggle(DisplayRiderValue.Time, false);
        Assert.False(copy.HasItem);
        Assert.Null(copy.ToDto(oslo).Settings.ItemId);
        copy.Toggle(DisplayRiderValue.Speed, false);
        Assert.Null(copy.ToDto(oslo).Settings.RiderValues);
    }

    [Fact]
    public void DraftRoundTripsAChallengePanel()
    {
        var id = Guid.NewGuid();
        var settings = new DisplayPanelSettingsDTO(Rows: 24, ColumnCount: 2, ChallengeId: id, ChallengeView: DisplayChallengeView.Goals);
        var panel = DisplayPanelDraft.From(new(0, DisplayPanelKind.Challenge, settings), TimeZoneInfo.Utc);
        Assert.Equal(settings, panel.ToDto(TimeZoneInfo.Utc).Settings);
        panel.Kind = DisplayPanelKind.LapTotals;
        Assert.Null(panel.ToDto(TimeZoneInfo.Utc).Settings.ChallengeId);
    }

    [Fact]
    public void DraftSendsCustomPeriodTimesInTheScreenZone()
    {
        var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
        var panel = new DisplayPanelDraft
        {
            Kind = DisplayPanelKind.LapTotals, PeriodKind = DisplayPeriodKind.FixedWindow,
            FromDate = new DateTime(2026, 12, 24), FromTime = new TimeSpan(18, 0, 0),
            ToDate = new DateTime(2026, 12, 26), ToTime = new TimeSpan(12, 30, 0)
        };
        var period = panel.ToDto(oslo).Settings.Period!;
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 17, 0, 0, TimeSpan.Zero), period.FromUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 11, 30, 0, TimeSpan.Zero), period.ToUtc);

        // An empty or midnight end time includes the whole end date.
        panel.ToTime = null;
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 23, 0, 0, TimeSpan.Zero), panel.ToDto(oslo).Settings.Period!.ToUtc);
        panel.ToTime = TimeSpan.Zero;
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 23, 0, 0, TimeSpan.Zero), panel.ToDto(oslo).Settings.Period!.ToUtc);

        // Summer time: 18:00 Oslo is 16:00 UTC; a wall clock in the spring-forward gap moves past it.
        panel.FromDate = new DateTime(2026, 7, 1);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 16, 0, 0, TimeSpan.Zero), panel.ToDto(oslo).Settings.Period!.FromUtc);
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), DisplayPanelDraft.Wall(new DateTime(2026, 3, 29), new TimeSpan(2, 30, 0), oslo));
    }

    [Fact]
    public void DraftLoadsCustomPeriodTimesAndRoundTripsThem()
    {
        var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
        var from = new DateTimeOffset(2026, 12, 24, 17, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero);
        var panel = DisplayPanelDraft.From(new(0, DisplayPanelKind.LapTotals,
            new(Period: new(DisplayPeriodKind.FixedWindow, FromUtc: from, ToUtc: to))), oslo);
        Assert.Equal((new DateTime(2026, 12, 24), new TimeSpan(18, 0, 0)), (panel.FromDate, panel.FromTime));
        // An end at local midnight is the whole previous day, with no end time.
        Assert.Equal(new DateTime(2026, 12, 31), panel.ToDate);
        Assert.Null(panel.ToTime);

        var copy = panel.Copy();
        copy.ToTime = new TimeSpan(20, 0, 0);
        var period = copy.ToDto(oslo).Settings.Period!;
        Assert.Equal(from, period.FromUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 19, 0, 0, TimeSpan.Zero), period.ToUtc);

        var reloaded = DisplayPanelDraft.From(copy.ToDto(oslo), oslo);
        Assert.Equal((new DateTime(2026, 12, 31), new TimeSpan(20, 0, 0)), (reloaded.ToDate, reloaded.ToTime));
    }

    [Fact]
    public void DraftKeepsCustomPeriodBoundsOffTheMinuteUntilTheirDateOrTimeChanges()
    {
        // 12:00:30 Oslo on 24 Dec to 18:30:15 Oslo on 31 Dec (set through the API): shown as 12:00 and 18:30.
        var from = new DateTimeOffset(2026, 12, 24, 11, 0, 30, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 12, 31, 17, 30, 15, TimeSpan.Zero);
        var dto = DisplayEditorDraft.New(Guid.NewGuid(), "Window", "window") with
        {
            TimeZone = "Europe/Oslo",
            Pages = [new(DisplayPageLayout.Single, 30, [new(0, DisplayPanelKind.Activity,
                new(Period: new(DisplayPeriodKind.FixedWindow, FromUtc: from, ToUtc: to)))])]
        };
        var draft = DisplayEditorDraft.From(dto);
        var panel = draft.Pages[0].Panels[0];
        Assert.Equal((new DateTime(2026, 12, 24), new TimeSpan(12, 0, 0)), (panel.FromDate, panel.FromTime));
        Assert.Equal((new DateTime(2026, 12, 31), new TimeSpan(18, 30, 0)), (panel.ToDate, panel.ToTime));

        // An unrelated edit sends the bounds back as loaded.
        draft.Name = "Renamed";
        var period = draft.ToDto().Pages[0].Panels[0].Settings.Period!;
        Assert.Equal(from, period.FromUtc);
        Assert.Equal(to, period.ToUtc);

        // The drawer works on a copy; changing one date moves only that bound, to the shown time on the new date.
        var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
        var copy = panel.Copy();
        copy.ToDate = new DateTime(2027, 1, 1);
        period = copy.ToDto(oslo).Settings.Period!;
        Assert.Equal(from, period.FromUtc);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 17, 30, 0, TimeSpan.Zero), period.ToUtc);
        copy.FromTime = null;
        period = copy.ToDto(oslo).Settings.Period!;
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 23, 0, 0, TimeSpan.Zero), period.FromUtc);
    }

    // Images

    [Fact]
    public async Task UploadRefusesLargeFilesLocallyAndShowsApiUploadCodes()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = Editor(api);
        await test.Run(async () =>
        {
            await test.Invoke("Upload", new BrowserFile("huge.png", "image/png", new byte[DisplayLimits.MaximumAssetBytes + 1]));
            Assert.Empty(api.Uploads);
            Assert.Equal("The image is larger than 1 MB.", test.Get<string>("_assetError"));

            await test.Invoke("Upload", new BrowserFile("notes.png", "image/png", Encoding.UTF8.GetBytes("plain text")));
            Assert.Single(api.Uploads);
            Assert.Equal("Use a PNG, JPEG, WebP or SVG image.", test.Get<string>("_assetError"));

            await test.Invoke("Upload", new BrowserFile("logo.svg", "image/svg+xml",
                Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 3 1\"><script>alert(1)</script></svg>")));
            Assert.Null(test.Get<string?>("_assetError"));
            Assert.Equal(DisplayContentTypes.Svg, api.Uploads[^1].ContentType);
            Assert.Equal("logo", api.Uploads[^1].Name);
            Assert.Contains("were removed: script", test.Get<string>("_sanitized"));
            Assert.Contains(test.Get<IReadOnlyList<DisplayAssetDTO>>("_assets"), asset => asset.Name == "logo");
            test.Set("_tab", 3);
            await test.Render();
            Assert.Contains("logo", test.Html);
        });
    }

    [Fact]
    public async Task DeletingAnImageInUseListsTheScreensThatUseIt()
    {
        var api = new FakeDisplaysAdministration();
        await using var test = Editor(api);
        await test.Run(async () =>
        {
            var logo = test.Get<IReadOnlyList<DisplayAssetDTO>>("_assets").Single(a => a.Id == DisplaySamples.LeftLogo);
            await test.Invoke("RemoveAsset", logo);
            var inUse = test.Get<(string Name, IReadOnlyList<DisplayReferenceDTO> References)?>("_inUse")!.Value;
            Assert.Equal(["jule-200", "lobby"], inUse.References.Select(r => r.Slug).Order());
            test.Set("_tab", 3);
            await test.Render();
            var html = WebUtility.HtmlDecode(test.Html);
            Assert.Contains("Sola Arena logo is in use and cannot be deleted", html);
            Assert.Contains($"href=\"/admin/displays/{FakeDisplaysAdministration.ChallengeId}\"", html);

            var unused = test.Get<IReadOnlyList<DisplayAssetDTO>>("_assets").Single(a => a.Id == DisplaySamples.Sponsors[0]);
            api.SaveElsewhere(FakeDisplaysAdministration.LobbyId, d => d with { Footer = d.Footer with { SponsorAssetIds = [] } });
            await test.Invoke("RemoveAsset", unused);
            Assert.DoesNotContain(test.Get<IReadOnlyList<DisplayAssetDTO>>("_assets"), a => a.Id == unused.Id);
        });
    }

    // Transport and BFF

    [Fact]
    public async Task WebAssemblyTransportReadsProblemCodesErrorsAndReferences()
    {
        var reference = new DisplayReferenceDTO(Guid.NewGuid(), "lobby", "Lobby");
        var replies = new Queue<HttpResponseMessage>(
        [
            Problem(HttpStatusCode.Conflict, new { code = DisplayErrorCodes.AssetInUse, displays = new[] { reference } }),
            Problem(HttpStatusCode.BadRequest, new { code = DisplayErrorCodes.Invalid, errors = new Dictionary<string, string[]> { ["data"] = ["too_large"] } }),
            Problem(HttpStatusCode.Conflict, new { code = DisplayErrorCodes.VersionConflict }),
            new HttpResponseMessage(HttpStatusCode.Forbidden),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(FakeDisplaysAdministration.Compose(FakeDisplaysAdministration.Lobby()), options: Json) }
        ]);
        var requests = new List<(string Method, string Path)>();
        var service = new DisplaysAdministrationHttpService(new HttpClient(new Stub(request =>
        {
            requests.Add((request.Method.Method, request.RequestUri!.PathAndQuery));
            return replies.Dequeue();
        })) { BaseAddress = new("https://ui.invalid/") });

        var inUse = await Assert.ThrowsAsync<DisplayUiException>(() => service.DeleteAssetAsync(reference.Id, default));
        Assert.True(inUse.IsAssetInUse);
        Assert.Equal(reference, Assert.Single(inUse.References));
        var invalid = await Assert.ThrowsAsync<DisplayUiException>(() => service.UploadAssetAsync(new("x", "AAAA"), default));
        Assert.Equal(["too_large"], invalid.Errors["data"]);
        Assert.True((await Assert.ThrowsAsync<DisplayUiException>(() => service.UpdateAsync(reference.Id, new(1, FakeDisplaysAdministration.Lobby()), default))).IsVersionConflict);
        Assert.Equal("NoPermission", (await Assert.ThrowsAsync<DisplayUiException>(() => service.ListAsync(null, default))).ResourceKey);
        Assert.True((await service.PreviewAsync(FakeDisplaysAdministration.Lobby(), default)).IsPreview);

        Assert.Equal(("DELETE", $"/api/admin/displays/assets/{reference.Id}"), requests[0]);
        Assert.Equal(("POST", "/api/admin/displays/assets"), requests[1]);
        Assert.Equal(("PUT", $"/api/admin/displays/{reference.Id}"), requests[2]);
        Assert.Equal(("GET", "/api/admin/displays"), requests[3]);
        Assert.Equal(("POST", "/api/admin/displays/preview"), requests[4]);
    }

    [Fact]
    public async Task ServerServiceMapsGeneratedClientProblems()
    {
        var reference = new DisplayReferenceDTO(Guid.NewGuid(), "lobby", "Lobby");
        var problem = new VeloTime.Module.Displays.Client.ProblemDetails { Code = DisplayErrorCodes.AssetInUse };
        problem.AdditionalProperties["displays"] = JsonSerializer.SerializeToElement(new[] { reference }, Json);
        var failure = await Assert.ThrowsAsync<DisplayUiException>(() => ServerDisplaysAdministrationService.Call<bool>(() =>
            throw new VeloTime.Module.Displays.Client.ApiException<VeloTime.Module.Displays.Client.ProblemDetails>("Conflict", 409, "", new Dictionary<string, IEnumerable<string>>(), problem, null)));
        Assert.True(failure.IsAssetInUse);
        Assert.Equal(reference, Assert.Single(failure.References));

        var validation = new VeloTime.Module.Displays.Client.HttpValidationProblemDetails
        {
            Code = DisplayErrorCodes.Invalid, Errors = new Dictionary<string, ICollection<string>> { ["slug"] = [DisplayRules.Taken] }
        };
        var invalid = await Assert.ThrowsAsync<DisplayUiException>(() => ServerDisplaysAdministrationService.Call<bool>(() =>
            throw new VeloTime.Module.Displays.Client.ApiException<VeloTime.Module.Displays.Client.HttpValidationProblemDetails>("Bad", 400, "", new Dictionary<string, IEnumerable<string>>(), validation, null)));
        Assert.Equal([DisplayRules.Taken], invalid.Errors["slug"]);
        var down = await Assert.ThrowsAsync<DisplayUiException>(() => ServerDisplaysAdministrationService.Call<bool>(() => throw new HttpRequestException("down")));
        Assert.Equal((503, DisplayErrorCodes.DependencyUnavailable), (down.Status, down.Code));
    }

    [Fact]
    public async Task BffNeedsTheDisplaysPolicyAndAntiforgeryAndRelaysProblems()
    {
        var api = new FakeDisplaysAdministration();
        await using var app = await Bff(api);
        var browser = new Browser(app.GetTestClient());

        using (var anonymous = await browser.Send(HttpMethod.Get, "/api/admin/displays")) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await browser.SignIn("statistics.admin");
        using (var forbidden = await browser.Send(HttpMethod.Get, "/api/admin/displays")) Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        await browser.SignIn("displays.admin");
        using (var list = await browser.Send(HttpMethod.Get, "/api/admin/displays"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.Equal("no-store", list.Headers.CacheControl?.ToString());
            Assert.Equal(2, (await list.Content.ReadFromJsonAsync<List<DisplaySummaryDTO>>(Json))!.Count);
        }
        using (var noToken = await browser.Send(HttpMethod.Post, "/api/admin/displays/preview", FakeDisplaysAdministration.Lobby()))
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Empty(api.Previews);

        await browser.Antiforgery();
        using (var preview = await browser.Send(HttpMethod.Post, "/api/admin/displays/preview", FakeDisplaysAdministration.Lobby()))
        {
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            Assert.True((await preview.Content.ReadFromJsonAsync<DisplayContentDTO>(Json))!.IsPreview);
        }
        using (var inUse = await browser.Send(HttpMethod.Delete, $"/api/admin/displays/assets/{DisplaySamples.LeftLogo}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, inUse.StatusCode);
            var failure = await Assert.ThrowsAsync<DisplayUiException>(() => DisplaysAdministrationHttpService.EnsureSuccess(inUse, default));
            Assert.Equal(2, failure.References.Count);
        }
        using (var stale = await browser.Send(HttpMethod.Put, $"/api/admin/displays/{FakeDisplaysAdministration.LobbyId}", new UpdateDisplayRequest(1, FakeDisplaysAdministration.Lobby())))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.True((await Assert.ThrowsAsync<DisplayUiException>(() => DisplaysAdministrationHttpService.EnsureSuccess(stale, default))).IsVersionConflict);
        }
        using (var invalid = await browser.Send(HttpMethod.Post, "/api/admin/displays", FakeDisplaysAdministration.Lobby() with { Slug = "Not A Slug" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal([DisplayRules.Invalid], (await Assert.ThrowsAsync<DisplayUiException>(() => DisplaysAdministrationHttpService.EnsureSuccess(invalid, default))).Errors["slug"]);
        }
        using (var created = await browser.Send(HttpMethod.Post, $"/api/admin/displays/{FakeDisplaysAdministration.LobbyId}/duplicate", new DuplicateDisplayRequest("lobby-2")))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.False((await created.Content.ReadFromJsonAsync<DisplayAdministrationDTO>(Json))!.Display.IsEnabled);
        }
    }

    // Helpers

    private static async Task<string> Rendered<T>(PageHarness<T> test, string preset) where T : IComponent
    {
        await test.Invoke("SelectPreset", preset);
        await test.Render();
        return test.Html;
    }

    private static int CountOf(string text, string value) => (text.Length - text.Replace(value, "").Length) / value.Length;

    private static PageHarness<DisplayEditor> Editor(FakeDisplaysAdministration api) =>
        new(api, new() { [nameof(DisplayEditor.DisplayId)] = FakeDisplaysAdministration.LobbyId });

    private static HttpResponseMessage Problem(HttpStatusCode status, object body) =>
        new(status) { Content = JsonContent.Create(body, body.GetType(), options: Json) };

    private static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }

    private sealed class BrowserFile(string name, string contentType, byte[] bytes) : IBrowserFile
    {
        public string Name => name;
        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
        public long Size => bytes.Length;
        public string ContentType => contentType;
        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
            bytes.Length > maxAllowedSize ? throw new IOException("Too large.") : new MemoryStream(bytes);
    }

    private static Task<WebApplication> Bff(IDisplaysAdministrationService api) => Bff(api, app => app.MapDisplayAdministrationBffEndpoints());

    /// <summary>A test server with <paramref name="api"/>, cookie sign-in at <c>/signin</c> and the routes under test.</summary>
    internal static async Task<WebApplication> Bff<TService>(TService api, Action<WebApplication> map, Action<IServiceCollection>? configure = null) where TService : class
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddSingleton(api);
        configure?.Invoke(builder.Services);
        builder.Services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = "OidcMustNotBeChallenged";
        }).AddCookie(options =>
        {
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        builder.Services.AddAdministrationAuthorization();
        builder.Services.UseLegacyTestAccess();
        builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
        var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.UseAntiforgery();
        app.MapGet("/signin", async (HttpContext http, string permission) =>
        {
            await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("sub", "admin"), new Claim(LegacyTestAccess.PermissionClaimType, permission)], "Cookies")));
            return Results.NoContent();
        });
        app.MapGet("/csrf", (HttpContext http, IAntiforgery csrf) => Results.Ok(csrf.GetAndStoreTokens(http).RequestToken));
        map(app);
        await app.StartAsync();
        return app;
    }

    /// <summary>A test client with a cookie jar and the antiforgery header.</summary>
    internal sealed class Browser(HttpClient client)
    {
        private readonly Dictionary<string, string> _cookies = [];
        private string? _token;

        public async Task SignIn(string permission)
        {
            using var response = await Send(HttpMethod.Get, "/signin?permission=" + permission);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        public async Task Antiforgery()
        {
            using var response = await Send(HttpMethod.Get, "/csrf");
            _token = await response.Content.ReadFromJsonAsync<string>();
        }

        public async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (_cookies.Count > 0) request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(pair => $"{pair.Key}={pair.Value}")));
            if (_token is not null) request.Headers.Add("X-CSRF-TOKEN", _token);
            if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
            var response = await client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
                foreach (var value in values)
                {
                    var pair = value.Split(';')[0].Split('=', 2);
                    _cookies[pair[0]] = pair[1];
                }
            return response;
        }
    }

    /// <summary>Static rendering of one admin component over the fake Displays API, with private-member access.</summary>
    internal sealed class PageHarness<T> : IAsyncDisposable where T : IComponent
    {
        private readonly ServiceProvider _provider;
        private readonly HtmlRenderer _renderer;
        private readonly Dictionary<string, object?> _parameters;
        private HtmlRootComponent _root;
        private T _component = default!;

        public PageHarness(FakeDisplaysAdministration api, Dictionary<string, object?>? parameters = null,
            System.Security.Claims.ClaimsPrincipal? user = null, Action<IServiceCollection>? configure = null)
        {
            _parameters = parameters ?? [];
            var services = new ServiceCollection();
            services.AddTestAuthenticationState(user ?? TestAccessRendering.PlatformAdministrator());
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddTestAdminFacilityChoice();
            services.AddSingleton<IJSRuntime, NoBrowser>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton<UnsavedChangesTracker>();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<IDisplaysAdministrationService>(api);
            services.AddSingleton<IFacilityService>(new DisplaySettingsBrowserHostTests.FakeFacilityService());
            services.AddSingleton<IStatisticsService>(new DisplaySettingsBrowserHostTests.FakeStatisticsService());
            services.AddSingleton<IChallengesService>(new FakeChallenges());
            configure?.Invoke(services);
            _provider = services.BuildServiceProvider();
            _renderer = new(_provider, _provider.GetRequiredService<ILoggerFactory>());
        }

        public string Html => _root.ToHtmlString();
        public NavigationManager Navigation => _provider.GetRequiredService<NavigationManager>();

        public Task Run(Func<Task> action) => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            try
            {
                _root = await _renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(Host.Capture)] = (Action<IComponent>)(value => _component = (T)value),
                    [nameof(Host.Parameters)] = _parameters,
                    [nameof(Host.Component)] = typeof(T)
                }));
                await _root.QuiescenceTask;
                await action();
            }
            finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous; }
        });

        public void Set(string name, object? value)
        {
            var field = Field(name);
            if (field is not null) field.SetValue(_component, value);
            else typeof(T).GetProperty(name, Hidden | BindingFlags.Public)!.SetValue(_component, value);
        }

        public TValue Get<TValue>(string name, params object?[] args) =>
            (TValue)(args.Length > 0 ? typeof(T).GetMethod(name, Hidden)!.Invoke(_component, args)
                : Field(name)?.GetValue(_component) ?? typeof(T).GetProperty(name, Hidden | BindingFlags.Public)?.GetValue(_component))!;

        public async Task Invoke(string name, params object?[] args)
        {
            var method = typeof(T).GetMethods(Hidden | BindingFlags.Public).First(m => m.Name == name && m.GetParameters().Length == args.Length);
            if (method.Invoke(_component, args.Length == 0 ? null : args) is Task task) await task;
            await _root.QuiescenceTask;
            await Render();
        }

        private static FieldInfo? Field(string name) => typeof(T).GetField(name, Hidden);

        public async ValueTask DisposeAsync() { await _renderer.DisposeAsync(); await _provider.DisposeAsync(); }

        /// <summary>Re-renders the captured component (static rendering has no event loop).</summary>
        public async Task Render()
        {
            typeof(ComponentBase).GetMethod("StateHasChanged", Hidden)!.Invoke(_component, null);
            await _root.QuiescenceTask;
        }
    }

    public sealed class Host : ComponentBase
    {
        [Parameter] public Action<IComponent>? Capture { get; set; }
        [Parameter] public Dictionary<string, object?> Parameters { get; set; } = [];
        [Parameter] public Type Component { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<CascadingValue<EffectiveDisplaySettings>>(0);
            builder.AddAttribute(1, "Value", EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US", CultureInfo.GetCultureInfo("en-US")));
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(child =>
            {
                child.OpenComponent(0, Component);
                child.AddMultipleAttributes(1, Parameters.Select(pair => new KeyValuePair<string, object>(pair.Key, pair.Value!)));
                child.AddComponentReferenceCapture(100, value => Capture?.Invoke((IComponent)value));
                child.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/displays");
        protected override void NavigateToCore(string uri, NavigationOptions options) => Uri = ToAbsoluteUri(uri).ToString();
    }

    private sealed class NoBrowser : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static component test.");
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static component test.");
    }
}

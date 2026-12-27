using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.TestSupport;
using VeloTime.WebUI.Mud.Challenges;
using VeloTime.WebUI.Mud.Client.Pages.Admin;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Endpoints;

namespace VeloTime.Platform.Test;

/// <summary>The challenge admin pages, their BFF routes and both transports (docs/challenges-plan.md phase 1).</summary>
public sealed class ChallengeAdministrationTests
{
    private const string Root = "/api/admin/challenges";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly EffectiveDisplaySettings English = Settings("en-US", "m");
    private static readonly EffectiveDisplaySettings Norwegian = Settings("nb-NO", "m");

    // The form

    [Theory]
    [InlineData(ChallengeMetric.Laps, "500", 500)]
    [InlineData(ChallengeMetric.Laps, "1,000", 1000)]
    [InlineData(ChallengeMetric.Laps, "1 000", 1000)]
    [InlineData(ChallengeMetric.ActiveDays, "10", 10)]
    [InlineData(ChallengeMetric.Distance, "100", 100_000)]
    [InlineData(ChallengeMetric.Distance, "12.5", 12_500)]
    [InlineData(ChallengeMetric.Distance, "12,5", 12_500)]
    [InlineData(ChallengeMetric.BestTime, "18.5", 18.5)]
    [InlineData(ChallengeMetric.BestTime, "1:15.250", 75.25)]
    [InlineData(ChallengeMetric.BestTime, "1:00:00", 3600)]
    public void GoalsAreReadInTheirEntryUnit(ChallengeMetric metric, string text, double expected)
    {
        Assert.True(ChallengeEditorDraft.TryGoal(metric, text, English, out var goal));
        Assert.Equal(expected, goal, 6);
    }

    [Theory]
    [InlineData(ChallengeMetric.Laps, "12.5")]
    [InlineData(ChallengeMetric.Laps, "0")]
    [InlineData(ChallengeMetric.Laps, "-5")]
    [InlineData(ChallengeMetric.ActiveDays, "ten")]
    [InlineData(ChallengeMetric.BestTime, "1:75")]
    [InlineData(ChallengeMetric.BestTime, "1.5:10")]
    [InlineData(ChallengeMetric.BestTime, "1:2:3:4")]
    public void GoalsThatDoNotReadAreRefused(ChallengeMetric metric, string text) =>
        Assert.False(ChallengeEditorDraft.TryGoal(metric, text, English, out _));

    [Fact]
    public void NorwegianAndImperialGoalsUseTheViewersFormat()
    {
        Assert.True(ChallengeEditorDraft.TryGoal(ChallengeMetric.BestTime, "1:15,250", Norwegian, out var time));
        Assert.Equal(75.25, time, 6);
        Assert.True(ChallengeEditorDraft.TryGoal(ChallengeMetric.Distance, "100", Settings("en-US", "ft"), out var miles));
        Assert.Equal(160_934.4, miles, 3);
    }

    [Fact]
    public void AnUntouchedDraftIsSentBackAsItWas()
    {
        var saved = FakeChallengesAdministration.Draft("A", "B", ChallengeMetric.Distance, new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero),
            [100_000.1234]);
        // The goal shows as 100 km in miles or kilometres, and keeps the stored metres.
        foreach (var display in new[] { English, Settings("en-US", "ft"), Norwegian })
        {
            var draft = ChallengeEditorDraft.FromSaved(saved, display);
            var signature = draft.Signature;
            Assert.Equivalent(saved, draft.Build(display, out var errors), strict: true);
            Assert.Empty(errors);
            Assert.Equal(signature, draft.Signature);
            draft.EnglishName = "Changed";
            Assert.NotEqual(signature, draft.Signature);
        }
    }

    [Fact]
    public void ANewZoneKeepsTheLocalTimesAndMovesTheInstants()
    {
        var draft = ChallengeEditorDraft.FromSaved(FakeChallengesAdministration.Draft("A", "B", ChallengeMetric.Laps,
            new(2027, 1, 1, 23, 0, 0, TimeSpan.Zero), new(2027, 2, 1, 23, 0, 0, TimeSpan.Zero), []), English);
        draft.SetTimeZone("Europe/London");
        var moved = draft.Build(English, out _)!;
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero), moved.From);
        Assert.Equal(new DateTimeOffset(2027, 2, 2, 0, 0, 0, TimeSpan.Zero), moved.To);

        draft.SetTimeZone("Nowhere/Land");
        Assert.Null(draft.Build(English, out var errors));
        Assert.Equal([ChallengeFieldCodes.Invalid], errors["timeZone"]);
    }

    [Fact]
    public void ANewChallengeRunsNextMonthAtTheFacilityForThoseWhoJoin()
    {
        var facility = Guid.NewGuid();
        // 1 January in Oslo, still December in UTC.
        var draft = ChallengeEditorDraft.New(facility, default, "Europe/Oslo", new(2026, 12, 31, 23, 30, 0, TimeSpan.Zero));
        draft.Goals[0] = "x";
        Assert.Null(draft.Build(English, out var errors));
        Assert.Equal([ChallengeFieldCodes.Invalid], errors["goals"]);
        draft.SetMetric(ChallengeMetric.ActiveDays);
        var request = draft.Build(English, out _)!;
        Assert.Equal(new DateTimeOffset(2027, 1, 31, 23, 0, 0, TimeSpan.Zero), request.From);
        Assert.Equal(new DateTimeOffset(2027, 2, 28, 23, 0, 0, TimeSpan.Zero), request.To);
        Assert.Equal(ChallengeEnrolment.Join, request.Enrolment);
        Assert.Equal([facility], request.FacilityIds);
        Assert.Empty(request.Goals);
    }

    // The pages

    [Fact]
    public async Task ListShowsEachChallengeWithItsStateAndHidesArchivedOnes()
    {
        var api = new FakeChallengesAdministration();
        await api.ActAsync(FakeChallengesAdministration.FinalId, ChallengeAdminAction.Archive, new(1), default);
        await using var test = Page<ChallengesList>(api);
        await test.Run(async () =>
        {
            foreach (var expected in new[] { "Christmas laps", "January distance", "Harness Arena", "data-state=\"running\"", "data-state=\"draft\"", "data-state=\"settling\"" })
                Assert.Contains(expected, test.Html);
            Assert.DoesNotContain("Autumn days", test.Html);
            test.Set("_archived", true);
            await test.Render();
            Assert.Contains("Autumn days", test.Html);
            test.Set("_facility", (Guid?)Guid.NewGuid());
            Assert.Empty(test.Get<IEnumerable<ChallengeSummaryDTO>>("Visible"));
        });
    }

    [Fact]
    public async Task EditorSavesADraftAndReportsRefusedFields()
    {
        var api = new FakeChallengesAdministration();
        await using var test = Editor(api, FakeChallengesAdministration.DraftId);
        await test.Run(async () =>
        {
            Assert.Contains("challenge-publish", test.Html);
            var draft = test.Get<ChallengeEditorDraft>("_draft");
            Assert.Equal("100", draft.Goals[0]);
            draft.EnglishName = " ";
            await test.Invoke("Save");
            Assert.Contains("Correct the marked fields.", test.Html);
            Assert.Equal("This field is required.", test.Get<string?>("Err", "english.name"));

            draft.EnglishName = "January kilometres";
            await test.Invoke("Save");
            Assert.Equal("January kilometres", (await api.GetAsync(FakeChallengesAdministration.DraftId, default)).Challenge.English.Name);
            Assert.DoesNotContain("Correct the marked fields.", test.Html);
            Assert.False(test.Get<bool>("Dirty"));
        });
    }

    [Fact]
    public async Task ANewChallengeStartsAtTheOnlyFacilityAndOpensAfterSaving()
    {
        var api = new FakeChallengesAdministration();
        await using var test = Page<ChallengeEditor>(api);
        await test.Run(async () =>
        {
            var draft = test.Get<ChallengeEditorDraft>("_draft");
            Assert.Equal([FakeChallengesAdministration.FacilityId], draft.FacilityIds);
            Assert.Equal("Europe/Oslo", draft.TimeZone);
            Assert.DoesNotContain("challenge-publish", test.Html);
            (draft.EnglishName, draft.NorwegianName) = ("New", "Ny");
            await test.Invoke("Save");
            var created = Assert.Single(await api.ListAsync(default), c => c.EnglishName == "New");
            Assert.EndsWith($"/admin/challenges/{created.Id}", test.Navigation.Uri);
        });
    }

    [Fact]
    public async Task AConflictKeepsTheEditsUntilTheUserChooses()
    {
        var api = new FakeChallengesAdministration();
        await using var test = Editor(api, FakeChallengesAdministration.RunningId);
        await test.Run(async () =>
        {
            Assert.Contains("Ida Solberg", test.Html);
            test.Get<ChallengeEditorDraft>("_draft").EnglishName = "Mine";
            api.SaveElsewhere(FakeChallengesAdministration.RunningId, c => c with { English = new("Theirs", null) });
            await test.Invoke("Save");
            Assert.Contains("challenge-conflict", test.Html);
            Assert.Equal("Theirs", (await api.GetAsync(FakeChallengesAdministration.RunningId, default)).Challenge.English.Name);
            await test.Invoke("KeepMine");
            Assert.DoesNotContain("challenge-conflict", test.Html);
            Assert.Equal("Mine", (await api.GetAsync(FakeChallengesAdministration.RunningId, default)).Challenge.English.Name);
        });
    }

    [Fact]
    public async Task StepsSendTheVersionAndReasonAndUpdateTheStatus()
    {
        var api = new FakeChallengesAdministration();
        await using var test = Editor(api, FakeChallengesAdministration.SettlingId);
        await test.Run(async () =>
        {
            await test.Invoke("Act", ChallengeAdminAction.Hold, "Checking a lap");
            Assert.Equal((ChallengeAdminAction.Hold, new ChallengeActionRequest(1, "Checking a lap")), Assert.Single(api.Actions));
            Assert.Contains("Reason: Checking a lap", test.Html);
            Assert.False(test.Get<bool>("CanFinish"));
            await test.Invoke("TabChanged", 3);
            Assert.Contains("Put on hold", test.Html);
        });
    }

    [Fact]
    public async Task TeamsHaveTheirOwnTabAndSettings()
    {
        var api = new FakeChallengesAdministration();
        await using var test = Editor(api, FakeChallengesAdministration.TeamsId);
        await test.Run(async () =>
        {
            Assert.Contains("challenge-team-best", test.Html);
            await test.Invoke("TabChanged", 2);
            Assert.Contains("Spin doctors", test.Html);
            Assert.Contains("3 of 6", test.Html);
            Assert.Contains("admin-rider-move", test.Html);
            await api.CreateTeamAsync(FakeChallengesAdministration.TeamsId, new("Third"), default);
            await test.Invoke("TabChanged", 4);
            Assert.Contains("Team made", test.Html);
            Assert.Contains("Third", test.Html);
            // Teams that exist also stop a challenge for everyone, where the team settings are hidden.
            await test.Invoke("TabChanged", 0);
            test.Get<ChallengeEditorDraft>("_draft").Enrolment = ChallengeEnrolment.Everyone;
            test.Set("_fieldErrors", new Dictionary<string, string[]> { ["teams"] = [ChallengeFieldCodes.InUse] });
            await test.Render();
            Assert.DoesNotContain("challenge-team-best", test.Html);
            Assert.Contains("There are already teams", test.Html);
        });
    }

    [Fact]
    public void TeamSettingsSurviveAndFollowTheMetricAndTheEnrolment()
    {
        var saved = FakeChallengesAdministration.Draft("A", "B", ChallengeMetric.Laps, new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero), []) with
        {
            Enrolment = ChallengeEnrolment.Join, Teams = new(ChallengeTeamRule.Total, null, 8, false, [500, 1000])
        };
        var draft = ChallengeEditorDraft.FromSaved(saved, English);
        var teams = draft.Build(English, out _)!.Teams!;
        Assert.Equal(saved.Teams, teams with { Goals = saved.Teams!.Goals });
        Assert.Equal([500, 1000], teams.Goals!);
        draft.TeamGoals[1] = "many";
        Assert.Null(draft.Build(English, out var errors));
        Assert.Equal(["teams.goals"], errors.Keys);
        draft.SetMetric(ChallengeMetric.BestTime);
        teams = draft.Build(English, out _)!.Teams!;
        Assert.Equal(new ChallengeTeamRulesDTO(ChallengeTeamRule.BestMembers, 3, 8, false), teams with { Goals = null });
        Assert.Empty(teams.Goals!);
        draft.Enrolment = ChallengeEnrolment.Everyone;
        Assert.Null(draft.Build(English, out _)!.Teams);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyPlatformAdministratorsSeeWithdrawAndAllFacilities(bool platform)
    {
        var user = platform ? TestAccessRendering.PlatformAdministrator()
            : TestAccessRendering.FacilityUser((AccessPermissions.ChallengesManage, FakeChallengesAdministration.FacilityId));
        await using var test = Editor(new(), FakeChallengesAdministration.FinalId, user);
        await test.Run(async () =>
        {
            await test.Invoke("TabChanged", 2);
            Assert.Contains("Private rider", test.Html);
            Assert.Contains("First place", test.Html);
            Assert.Equal(platform, test.Html.Contains(">Withdraw<"));
            await test.Invoke("TabChanged", 0);
            Assert.Equal(platform, test.Html.Contains("challenge-all-facilities"));
            Assert.DoesNotContain("challenge-save", test.Html);
        });
    }

    // Transports and BFF

    [Fact]
    public async Task ServerServiceMapsGeneratedClientProblems()
    {
        var none = new Dictionary<string, IEnumerable<string>>();
        var conflict = await Assert.ThrowsAsync<ChallengeUiException>(() => ChallengeCalls.Call<bool>(() =>
            throw new ApiException<ProblemDetails>("Conflict", 409, "", none, new() { Code = ChallengeErrorCodes.VersionConflict }, null)));
        Assert.True(conflict.IsVersionConflict);
        var invalid = await Assert.ThrowsAsync<ChallengeUiException>(() => ChallengeCalls.Call<bool>(() =>
            throw new ApiException<HttpValidationProblemDetails>("Bad", 400, "", none,
                new() { Code = ChallengeErrorCodes.Invalid, Errors = new Dictionary<string, ICollection<string>> { ["to"] = [ChallengeFieldCodes.EndsBeforeStart] } }, null)));
        Assert.Equal([ChallengeFieldCodes.EndsBeforeStart], invalid.Errors["to"]);
        var down = await Assert.ThrowsAsync<ChallengeUiException>(() => ChallengeCalls.Call<bool>(() => throw new HttpRequestException("down")));
        Assert.Equal((503, "ChallengesDependencyUnavailable"), (down.Status, down.ResourceKey));
        foreach (var gaveUp in new Exception[] { new Polly.Timeout.TimeoutRejectedException(), new Polly.CircuitBreaker.BrokenCircuitException() })
            Assert.Equal(503, (await Assert.ThrowsAsync<ChallengeUiException>(() => ChallengeCalls.Call<bool>(() => throw gaveUp))).Status);
    }

    [Fact]
    public async Task BffNeedsThePermissionAndAntiforgeryAndServesTheWebAssemblyTransport()
    {
        var api = new FakeChallengesAdministration();
        await using var app = await DisplayAdministrationTests.Bff<IChallengesAdministrationService>(api, a => a.MapChallengeAdministrationBffEndpoints());
        var browser = new DisplayAdministrationTests.Browser(app.GetTestClient());

        using (var anonymous = await browser.Send(HttpMethod.Get, Root)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await browser.SignIn("displays.admin");
        using (var forbidden = await browser.Send(HttpMethod.Get, Root)) Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await browser.SignIn(LegacyTestAccess.GlobalPermission);
        using (var list = await browser.Send(HttpMethod.Get, Root)) Assert.Equal("no-store", list.Headers.CacheControl?.ToString());
        using (var noToken = await browser.Send(HttpMethod.Post, $"{Root}/{FakeChallengesAdministration.RunningId}/cancel", new ChallengeActionRequest(1)))
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Empty(api.Actions);
        await browser.Antiforgery();

        // The WebAssembly service through the same browser: every route it calls exists here.
        var service = new ChallengesAdministrationHttpService(new HttpClient(new ThroughBrowser(browser)) { BaseAddress = new("https://ui.invalid/") });
        Assert.Equal(5, (await service.ListAsync(default)).Count);
        var draft = await service.GetAsync(FakeChallengesAdministration.DraftId, default);
        var updated = await service.UpdateAsync(draft.Id, new(draft.Version, draft.Challenge with { SettlingHours = 24 }), default);
        Assert.Equal(24, updated.Challenge.SettlingHours);
        Assert.True((await Assert.ThrowsAsync<ChallengeUiException>(() => service.UpdateAsync(draft.Id, new(draft.Version, draft.Challenge), default))).IsVersionConflict);
        var invalid = await Assert.ThrowsAsync<ChallengeUiException>(() => service.CreateAsync(draft.Challenge with { FacilityIds = [] }, default));
        Assert.Equal([ChallengeFieldCodes.Required], invalid.Errors["facilityIds"]);
        var copy = await service.CopyAsync(draft.Id, true, default);
        Assert.True(api.CopiedTeams);
        await service.DeleteAsync((await service.CopyAsync(draft.Id, false, default)).Id, default);
        Assert.False(api.CopiedTeams);
        await service.DeleteAsync(copy.Id, default);
        Assert.Equal("ChallengesNotFound", (await Assert.ThrowsAsync<ChallengeUiException>(() => service.GetAsync(copy.Id, default))).ResourceKey);
        var version = updated.Version;
        foreach (var action in Enum.GetValues<ChallengeAdminAction>())
            version = (await service.ActAsync(draft.Id, action, new(version, "why"), default)).Version;
        Assert.Equal(Enum.GetValues<ChallengeAdminAction>(), api.Actions.Select(a => a.Action));
        Assert.All(api.Actions, a => Assert.Equal("why", a.Request.Reason));
        Assert.Equal(10, (await service.GetStandingsAsync(FakeChallengesAdministration.RunningId, default)).Rows.Count);
        var trophy = (await service.ListTrophiesAsync(FakeChallengesAdministration.FinalId, default))[0];
        await service.WithdrawTrophyAsync(FakeChallengesAdministration.FinalId, trophy.Id, new("Not on the track"), default);
        Assert.Equal("Not on the track", (await service.ListTrophiesAsync(FakeChallengesAdministration.FinalId, default))[0].WithdrawnReason);
        Assert.Equal(ChallengeActions.TrophyWithdrawn, (await service.GetHistoryAsync(FakeChallengesAdministration.FinalId, default))[0].Action);
        var id = FakeChallengesAdministration.TeamsId;
        var team = (await service.CreateTeamAsync(id, new("Third"), default)).Teams[2];
        Assert.Equal("Fourth", (await service.RenameTeamAsync(id, team.Id, new("Fourth"), default)).Teams[2].Name);
        var rider = (await service.GetTeamsAsync(id, default)).Riders[0];
        Assert.Equal(1, (await service.MoveRiderAsync(id, rider.Id, new(team.Id), default)).Teams[2].MemberCount);
        Assert.Null((await service.RemoveTeamAsync(id, team.Id, default)).Riders[0].TeamId);
    }

    private static DisplayAdministrationTests.PageHarness<T> Page<T>(FakeChallengesAdministration api, Dictionary<string, object?>? parameters = null,
        ClaimsPrincipal? user = null) where T : IComponent =>
        new(new FakeDisplaysAdministration(), parameters, user, services => services.AddSingleton<IChallengesAdministrationService>(api));

    private static DisplayAdministrationTests.PageHarness<ChallengeEditor> Editor(FakeChallengesAdministration api, Guid id, ClaimsPrincipal? user = null) =>
        Page<ChallengeEditor>(api, new() { [nameof(ChallengeEditor.ChallengeId)] = (Guid?)id }, user);

    private static EffectiveDisplaySettings Settings(string locale, string distanceUnit) =>
        EffectiveDisplaySettings.Create(new(distanceUnit, "km/h", "utc", null), "Europe/Oslo", locale, CultureInfo.GetCultureInfo(locale));

    internal sealed class ThroughBrowser(DisplayAdministrationTests.Browser browser) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await browser.Send(request.Method, request.RequestUri!.PathAndQuery,
                request.Content is null ? null : JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(cancellationToken), Json));
    }
}

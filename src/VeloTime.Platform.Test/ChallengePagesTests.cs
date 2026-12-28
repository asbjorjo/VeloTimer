using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Layout;
using VeloTime.WebUI.Mud.Client.Pages.Me;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Endpoints;
using JoinTeam = VeloTime.WebUI.Mud.Client.Pages.Challenges.JoinTeam;
using ChallengeDetail = VeloTime.WebUI.Mud.Client.Pages.Challenges.Detail;
using ChallengeList = VeloTime.WebUI.Mud.Client.Pages.Challenges.Index;

namespace VeloTime.Platform.Test;

/// <summary>The riders' challenge pages and their BFF routes.</summary>
public sealed class ChallengePagesTests
{
    private const string Root = "/api/challenges";

    [Fact]
    public async Task ListShowsWhereTheRiderTakesPartFirstAndOffersToJoinTheOthers()
    {
        await using var test = Page<ChallengeList>(new());
        await test.Run(() =>
        {
            var html = WebUtility.HtmlDecode(test.Html);
            var groups = new[] { "ChallengesTakingPartIn", "ChallengesOpenToRiders", "ChallengesFinished" }.Select(g => html.IndexOf($"data-testid=\"{g}\"", StringComparison.Ordinal)).ToList();
            Assert.All(groups, at => Assert.True(at >= 0));
            Assert.Equal(groups.Order(), groups);
            Assert.Contains("312 laps", html);
            Assert.Contains("Watt and see", html);
            Assert.Contains("188 laps to goal 3", html);
            Assert.Contains("57 laps behind no. 2", html);
            // Three are open and not joined.
            Assert.Equal(3, html.Split("data-testid=\"challenge-join\"").Length - 1);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task JoiningAndLeavingUpdateThePage()
    {
        var api = new FakeChallenges();
        await using var test = Detail(api, FakeChallenges.JoinedId);
        await test.Run(async () =>
        {
            Assert.Contains("challenge-join", test.Html);
            Assert.DoesNotContain("challenge-leave", test.Html);
            await test.Invoke("Changed", await api.JoinAsync(FakeChallenges.JoinedId, default));
            Assert.Contains("challenge-leave", test.Html);
            Assert.Contains("Nothing counted yet", test.Html);
            Assert.Contains("10 days to goal 1", test.Html);
            await test.Invoke("Changed", await api.LeaveAsync(FakeChallenges.JoinedId, default));
            Assert.Contains("challenge-join", test.Html);
        });
    }

    [Fact]
    public async Task AFinalChallengeShowsTheResultAndTheTrophiesWonThere()
    {
        await using var test = Detail(new(), FakeChallenges.FinalId);
        await test.Run(() =>
        {
            Assert.Contains("Final result", test.Html);
            Assert.Contains("data-artwork=\"distance-gold\"", test.Html);
            Assert.Contains("data-artwork=\"distance-goal-2\"", test.Html);
            Assert.DoesNotContain("data-artwork=\"laps-silver\"", test.Html);
            Assert.Contains("highlight", test.Html);
            Assert.DoesNotContain("challenge-join", test.Html);
            Assert.DoesNotContain("challenge-leave", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ARefreshAskedForBeforeJoiningDoesNotBringTheOldStateBack()
    {
        var api = new FakeChallenges();
        await using var test = Detail(api, FakeChallenges.JoinedId);
        await test.Run(async () =>
        {
            var answer = new TaskCompletionSource();
            var shown = await api.GetAsync(FakeChallenges.JoinedId, default);
            await test.Invoke("Changed", shown);
            api.Before = () => answer.Task;
            var refresh = test.Invoke("RefreshOnceAsync", shown);
            await test.Invoke("Changed", await api.JoinAsync(FakeChallenges.JoinedId, default));
            answer.SetResult();
            await refresh;
            Assert.Contains("challenge-leave", test.Html);
        });
    }

    [Fact]
    public async Task TrophiesThatCannotBeReadOnlyLeaveTheCardsOut()
    {
        await using var test = Detail(new() { TrophiesFail = () => new Polly.Timeout.TimeoutRejectedException() }, FakeChallenges.FinalId);
        await test.Run(() =>
        {
            Assert.Contains("Final result", test.Html);
            Assert.DoesNotContain("data-testid=\"trophy\"", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task AnUnknownChallengeSaysItIsNotAvailable()
    {
        await using var test = Detail(new(), Guid.NewGuid());
        await test.Run(() =>
        {
            Assert.Contains("This challenge is not available", test.Html);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrophiesAreTheRidersOwnOrTheCoachedRiders(bool coached)
    {
        var api = new FakeChallenges();
        Guid? rider = coached ? Guid.NewGuid() : null;
        await using var test = Page<Trophies>(api, new() { [nameof(Trophies.RiderId)] = rider });
        await test.Run(() =>
        {
            Assert.Equal([rider], api.Riders);
            Assert.Equal(5, test.Html.Split("data-testid=\"trophy\"").Length - 1);
            Assert.Contains("Third place", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void WordsFollowTheUnitTheMetricAndTheChallengesOwnDays()
    {
        var L = new ServiceCollection().AddLogging().AddLocalization(o => o.ResourcesPath = "Resources").BuildServiceProvider()
            .GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<VeloTime.WebUI.Mud.Client.SharedResource>>();
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("nb-NO");
        try
        {
            var display = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "nb-NO", CultureInfo.GetCultureInfo("nb-NO"));
            // 1 to 31 January in Oslo, from the last hour of December in UTC.
            Assert.Equal("01.01.2027 – 31.01.2027", ChallengeWords.Period(display, new(2026, 12, 31, 23, 0, 0, TimeSpan.Zero), new(2027, 1, 31, 23, 0, 0, TimeSpan.Zero), "Europe/Oslo"));
            var api = new FakeChallenges();
            var time = api.GetAsync(FakeChallenges.BestTimeId, default).Result;
            Assert.Equal("0,337 s bak nr. 1", ChallengeWords.ToNextPlace(L, display, time));
            Assert.Equal("0,418 s til mål 2", ChallengeWords.ToNextGoal(L, display, time));
            Assert.Equal("Mål 1: 13,000", ChallengeWords.ToNextGoal(L, display, time with { Progress = new(null, null, null, 0, null, null, null) }));
            var laps = api.GetAsync(FakeChallenges.RunningId, default).Result;
            Assert.Equal("1 runde til mål 3", ChallengeWords.ToNextGoal(L, display, laps with { Progress = laps.Progress! with { Score = 499 } }));
            Assert.Null(ChallengeWords.ToNextGoal(L, display, laps with { Progress = laps.Progress! with { GoalLevel = 3 } }));
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    [Fact]
    public async Task BffNeedsASignInAndAntiforgeryAndServesTheWebAssemblyTransport()
    {
        var api = new FakeChallenges();
        await using var app = await DisplayAdministrationTests.Bff<IChallengesService>(api, a => a.MapChallengeBffEndpoints());
        var browser = new DisplayAdministrationTests.Browser(app.GetTestClient());

        using (var anonymous = await browser.Send(HttpMethod.Get, Root)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await browser.SignIn("nothing.special");
        using (var list = await browser.Send(HttpMethod.Get, Root)) Assert.Equal("no-store", list.Headers.CacheControl?.ToString());
        using (var noToken = await browser.Send(HttpMethod.Put, $"{Root}/{FakeChallenges.JoinedId}/participation"))
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Null((await api.GetAsync(FakeChallenges.JoinedId, default)).Progress);
        await browser.Antiforgery();

        // The WebAssembly service through the same browser: every route it calls exists here.
        var service = new ChallengesHttpService(new HttpClient(new ChallengeAdministrationTests.ThroughBrowser(browser)) { BaseAddress = new("https://ui.invalid/") });
        Assert.Equal(7, (await service.ListAsync(default)).Count);
        Assert.NotNull((await service.JoinAsync(FakeChallenges.JoinedId, default)).Progress);
        Assert.Null((await service.LeaveAsync(FakeChallenges.JoinedId, default)).Progress);
        Assert.Equal(312, (await service.GetAsync(FakeChallenges.RunningId, default)).Progress!.Score);
        Assert.Equal(6, (await service.GetRankingAsync(FakeChallenges.RunningId, default)).Rows.Count);
        Assert.Equal(ChallengeErrorCodes.WrongState, (await Assert.ThrowsAsync<ChallengeUiException>(() => service.LeaveAsync(FakeChallenges.FinalId, default))).Code);
        var rider = Guid.NewGuid();
        Assert.Equal(3, (await service.ListTakingPartAsync(null, default)).Count);
        await service.ListTakingPartAsync(rider, default);
        Assert.Equal(5, (await service.ListTrophiesAsync(null, default)).Count);
        await service.ListTrophiesAsync(rider, default);
        Assert.Equal([null, rider, null, rider], api.Riders);
    }

    [Fact]
    public async Task TeamRoutesServeTheWebAssemblyTransport()
    {
        var id = FakeChallenges.TeamsUpcomingId;
        var api = new FakeChallenges();
        await using var app = await DisplayAdministrationTests.Bff<IChallengesService>(api, a => a.MapChallengeBffEndpoints());
        var browser = new DisplayAdministrationTests.Browser(app.GetTestClient());
        await browser.SignIn("nothing.special");
        using (var noToken = await browser.Send(HttpMethod.Post, $"{Root}/{id}/team", new ChallengeTeamNameRequest("Hidden"))) Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        await browser.Antiforgery();
        var service = new ChallengesHttpService(new HttpClient(new ChallengeAdministrationTests.ThroughBrowser(browser)) { BaseAddress = new("https://ui.invalid/") });
        Assert.Equal(404, (await Assert.ThrowsAsync<ChallengeUiException>(() => service.GetTeamAsync(id, default))).Status);
        Assert.Equal("The sprinters", (await service.PreviewTeamAsync(id, new(FakeChallenges.InviteToken), default)).Name);
        Assert.Equal(4, (await service.JoinTeamAsync(id, new(FakeChallenges.InviteToken), default)).Members.Count);
        await service.LeaveTeamAsync(id, default);
        Assert.Equal([ChallengeFieldCodes.Taken], (await Assert.ThrowsAsync<ChallengeUiException>(() => service.CreateTeamAsync(id, new("The sprinters"), default))).Errors["name"]);
        Assert.Equal("new-invite", (await service.CreateTeamAsync(id, new("Mine"), default)).InviteToken);
        Assert.Equal("Ours", (await service.RenameTeamAsync(id, new("Ours"), default)).Name);
        api.JoinedByAnother(id, "Lars Bakke");
        var other = (await service.GetTeamAsync(id, default)).Members[1];
        Assert.Single((await service.RemoveTeamMemberAsync(id, other.Id, default)).Members);
        Assert.Equal("replaced-invite", (await service.ReplaceTeamInviteAsync(id, default)).InviteToken);
        Assert.Equal(ChallengeErrorCodes.TeamsLocked, (await Assert.ThrowsAsync<ChallengeUiException>(() => service.LeaveTeamAsync(FakeChallenges.TeamsRunningId, default))).Code);
    }

    [Fact]
    public async Task ACaptainSeesTheTeamAndItsLinkUntilTheStart()
    {
        var api = new FakeChallenges();
        await using var test = Detail(api, FakeChallenges.TeamsUpcomingId);
        await test.Run(async () =>
        {
            Assert.Contains("team-create", test.Html);
            Assert.Contains("You were on Watt and see last time.", test.Html);
            Assert.Contains("Spin doctors", test.Html);
            Assert.DoesNotContain("data-testid=\"challenge-ranking\"", test.Html);
            await api.CreateTeamAsync(FakeChallenges.TeamsUpcomingId, new("Mine"), default);
            api.JoinedByAnother(FakeChallenges.TeamsUpcomingId, "Lars Bakke");
            await test.Invoke("Changed", await api.GetAsync(FakeChallenges.TeamsUpcomingId, default));
            Assert.DoesNotContain("team-create", test.Html);
            Assert.Contains($"/challenges/{FakeChallenges.TeamsUpcomingId}/join/new-invite", test.Html);
            Assert.Contains("Kari Nordmann (you)", test.Html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(test.Html, "team-remove-member"));
        });
    }

    [Fact]
    public async Task ALockedTeamShowsWhoCountsAndNothingToChange()
    {
        await using var test = Detail(new(), FakeChallenges.TeamsRunningId);
        await test.Run(() =>
        {
            Assert.Equal(5, test.Html.Split("data-testid=\"team-member\"").Length - 1);
            Assert.Contains("Private rider", test.Html);
            Assert.Equal(1, test.Html.Split("(does not count)").Length - 1);
            Assert.Contains("1,042", test.Html);
            Assert.Contains("The team has 189 laps to goal 2", test.Html);
            Assert.Equal(2, test.Html.Split("challenge-team-goal-prize").Length - 1);
            foreach (var hidden in new[] { "team-invite", "team-rename", "team-leave", "team-remove-member" }) Assert.DoesNotContain($"\"{hidden}\"", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task AnInviteLinkShowsTheTeamAndJoinsIt()
    {
        var api = new FakeChallenges();
        await using var test = Page<JoinTeam>(api, new() { [nameof(JoinTeam.ChallengeId)] = FakeChallenges.TeamsUpcomingId, [nameof(JoinTeam.Token)] = FakeChallenges.InviteToken });
        await test.Run(async () =>
        {
            Assert.Contains("The sprinters", test.Html);
            Assert.Contains("3 of 6 places taken", test.Html);
            await test.Invoke("Join");
            Assert.EndsWith(RiderRoutes.Challenge(FakeChallenges.TeamsUpcomingId), test.Navigation.Uri);
            Assert.Equal("The sprinters", (await api.GetAsync(FakeChallenges.TeamsUpcomingId, default)).Progress!.Team!.Name);
        });
    }

    [Fact]
    public async Task AnOldInviteLinkSaysSo()
    {
        await using var test = Page<JoinTeam>(new(), new() { [nameof(JoinTeam.ChallengeId)] = FakeChallenges.TeamsUpcomingId, [nameof(JoinTeam.Token)] = "old" });
        await test.Run(() =>
        {
            Assert.Contains("This invite link does not work any more", test.Html);
            Assert.DoesNotContain("team-join", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void ChallengesBelongWithTheResults()
    {
        Assert.Equal(AppArea.Results, AppAreas.FromPath(RiderRoutes.Challenge(Guid.NewGuid())));
        Assert.Equal(AppArea.MyRiding, AppAreas.FromPath(RiderRoutes.Trophies));
    }

    private static DisplayAdministrationTests.PageHarness<T> Page<T>(FakeChallenges api, Dictionary<string, object?>? parameters = null) where T : IComponent =>
        new(new FakeDisplaysAdministration(), parameters, null, services => services.AddSingleton<IChallengesService>(api)
            .AddSingleton(PlatformServiceTests.TestProxy.Create<IRiderSessionService>((_, _) => throw new HttpRequestException())));

    private static DisplayAdministrationTests.PageHarness<ChallengeDetail> Detail(FakeChallenges api, Guid id) =>
        Page<ChallengeDetail>(api, new() { [nameof(ChallengeDetail.ChallengeId)] = id });
}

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
            Assert.Contains("188 laps to goal 3", html);
            Assert.Contains("57 laps behind no. 2", html);
            // Two are open and not joined.
            Assert.Equal(2, html.Split("data-testid=\"challenge-join\"").Length - 1);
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
            Assert.Equal("Mål 1: 13,000", ChallengeWords.ToNextGoal(L, display, time with { Progress = new(null, null, null, 0, null, null) }));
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
        Assert.Equal(5, (await service.ListAsync(default)).Count);
        Assert.NotNull((await service.JoinAsync(FakeChallenges.JoinedId, default)).Progress);
        Assert.Null((await service.LeaveAsync(FakeChallenges.JoinedId, default)).Progress);
        Assert.Equal(312, (await service.GetAsync(FakeChallenges.RunningId, default)).Progress!.Score);
        Assert.Equal(6, (await service.GetRankingAsync(FakeChallenges.RunningId, default)).Rows.Count);
        Assert.Equal(ChallengeErrorCodes.WrongState, (await Assert.ThrowsAsync<ChallengeUiException>(() => service.LeaveAsync(FakeChallenges.FinalId, default))).Code);
        var rider = Guid.NewGuid();
        Assert.Equal(2, (await service.ListTakingPartAsync(null, default)).Count);
        await service.ListTakingPartAsync(rider, default);
        Assert.Equal(5, (await service.ListTrophiesAsync(null, default)).Count);
        await service.ListTrophiesAsync(rider, default);
        Assert.Equal([null, rider, null, rider], api.Riders);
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

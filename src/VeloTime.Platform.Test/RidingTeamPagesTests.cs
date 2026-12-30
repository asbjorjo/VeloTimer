using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.WebUI.Mud.Client.Layout;
using VeloTime.WebUI.Mud.Client.Pages.Me;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Endpoints;

namespace VeloTime.Platform.Test;

/// <summary>The riding team pages (docs/team-pursuit-plan.md) and their BFF routes.</summary>
public sealed class RidingTeamPagesTests
{
    [Fact]
    public async Task TheListShowsEachTeamAndTheUsersRoleInIt()
    {
        await using var test = Page<Teams>(new());
        await test.Run(() =>
        {
            Assert.Contains($"href=\"me/teams/{FakeRidingTeams.ManagedId}\"", test.Html);
            Assert.Contains("4 riders", test.Html);
            Assert.Contains("1 rider<", test.Html);
            Assert.Contains("data-state=\"coach\"", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task WithoutTeamsThePageOffersToCreateOne()
    {
        await using var test = Page<Teams>(new(empty: true));
        await test.Run(() =>
        {
            Assert.Contains("in a team yet", WebUtility.HtmlDecode(test.Html));
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(test.Html, "riding-team-create"));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task AManagerSeesTheLinksAndCanChangePeople()
    {
        var api = new FakeRidingTeams();
        await using var test = TeamPage(api, FakeRidingTeams.ManagedId);
        await test.Run(async () =>
        {
            Assert.Contains("/me/teams/join/riders-link", test.Html);
            Assert.Contains("/me/teams/join/coaches-link", test.Html);
            Assert.Contains("Kari Nordmann (you)", test.Html);
            Assert.Contains("Unnamed", test.Html);
            Assert.Contains("4 of 12 places taken", test.Html);
            // Everyone but the user themself has a menu.
            Assert.Equal(4, test.Html.Split("aria-label=\"Manage ").Length - 1);

            var ida = (await api.GetAsync(FakeRidingTeams.ManagedId, default)).People.Single(p => p.UserId == FakeRidingTeams.Ida);
            await test.Invoke("SetManager", ida);
            await test.Invoke("ReplaceLink", RidingTeamRoles.Rider);
            Assert.Contains("/me/teams/join/replaced-link", test.Html);
            await test.Invoke("Remove", ida);
            Assert.DoesNotContain("Ida Berg", test.Html);
            Assert.Equal([$"manager {ida.UserId} True", "link rider", $"remove {ida.UserId}"], api.Calls);
        });
    }

    [Fact]
    public async Task OthersSeeThePeopleAndCanOnlyLeave()
    {
        var api = new FakeRidingTeams();
        await using var test = TeamPage(api, FakeRidingTeams.CoachedId);
        await test.Run(async () =>
        {
            Assert.Contains("Ida Berg", test.Html);
            foreach (var hidden in new[] { "riding-team-links", "riding-team-rename", "riding-team-delete", "aria-label=\"Manage " }) Assert.DoesNotContain(hidden, test.Html);
            await test.Invoke("Leave");
            Assert.Equal([$"remove {FakeRidingTeams.Me}"], api.Calls);
            Assert.EndsWith(RiderRoutes.Teams, test.Navigation.Uri);
        });
    }

    [Fact]
    public async Task ARefusedChangeKeepsTheTeamOnThePage()
    {
        var api = new FakeRidingTeams { Refuse = new(409, AccessProblemCodes.LastTeamManager) };
        await using var test = TeamPage(api, FakeRidingTeams.ManagedId);
        await test.Run(async () =>
        {
            await test.Invoke("Leave");
            Assert.Contains("Kari Nordmann (you)", test.Html);
            Assert.DoesNotContain(RiderRoutes.Teams, test.Navigation.Uri);
        });
    }

    [Fact]
    public async Task ATeamTheUserIsNotInSaysSo()
    {
        await using var test = TeamPage(new(), Guid.NewGuid());
        await test.Run(() =>
        {
            Assert.Contains("You are not in this team", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ARidersLinkSaysWhatIsSharedBeforeJoining()
    {
        var api = new FakeRidingTeams();
        await using var test = Join(api, FakeRidingTeams.RiderInvite);
        await test.Run(async () =>
        {
            Assert.Contains("The breakaway", test.Html);
            Assert.Contains("The team has 3 riders so far.", test.Html);
            Assert.Contains("From today, everyone in the team, coaches included, sees the efforts you ride together", test.Html);
            Assert.Contains("the name from your account", test.Html);
            Assert.Contains("personal bests and your power stay private", test.Html);
            Assert.Empty(api.Calls);
            await test.Invoke("Join");
            Assert.EndsWith(RiderRoutes.Team(FakeRidingTeams.InvitingId), test.Navigation.Uri);
        });
    }

    [Theory]
    [InlineData(FakeRidingTeams.CoachInvite, "you stop sharing", true)]
    [InlineData("riders-link", "You are already in this team", false)]
    [InlineData(FakeRidingTeams.FullInvite, "The team is full", false)]
    [InlineData("old", "This invite link doesn't work any more", false)]
    public async Task LinksThatChangeNothingOrTooMuchSaySo(string token, string text, bool canJoin)
    {
        await using var test = Join(new(), token);
        await test.Run(() =>
        {
            Assert.Contains(text, WebUtility.HtmlDecode(test.Html));
            Assert.Equal(canJoin, test.Html.Contains("data-testid=\"riding-team-join\""));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void TeamsBelongWithMyRiding()
    {
        Assert.Equal(AppArea.MyRiding, AppAreas.FromPath(RiderRoutes.Team(Guid.NewGuid())));
        Assert.Equal(AppArea.MyRiding, AppAreas.FromPath(RiderRoutes.RidingTeamInvite("token")));
    }

    [Fact]
    public async Task BffNeedsASignInAndAntiforgeryAndServesTheWebAssemblyTransport()
    {
        var api = new FakeRidingTeams();
        await using var app = await DisplayAdministrationTests.Bff<IRidingTeamsService>(api, a => a.MapRidingTeamBffEndpoints());
        var browser = new DisplayAdministrationTests.Browser(app.GetTestClient());
        using (var anonymous = await browser.Send(HttpMethod.Get, AccessRoutes.Teams)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await browser.SignIn("none");
        using (var list = await browser.Send(HttpMethod.Get, AccessRoutes.Teams)) Assert.Equal("no-store", list.Headers.CacheControl?.ToString());
        using (var noToken = await browser.Send(HttpMethod.Post, AccessRoutes.Teams, new CreateRidingTeamRequest("New", true))) Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Empty(api.Calls);
        await browser.Antiforgery();

        // The WebAssembly service through the same browser: every route it calls exists here.
        var service = new RidingTeamsHttpService(new HttpClient(new ChallengeAdministrationTests.ThroughBrowser(browser)) { BaseAddress = new("https://ui.invalid/") });
        Assert.Equal(2, (await service.ListAsync(default)).Count);
        var team = await service.CreateAsync(new("New", false), default);
        Assert.Equal((RidingTeamRoles.Coach, true), (team.Role, team.Manages));
        Assert.Equal("Newer", (await service.RenameAsync(team.Id, "Newer", default)).Name);
        Assert.Equal("replaced-link", (await service.ReplaceLinkAsync(team.Id, RidingTeamRoles.Coach, default)).CoachLink);
        Assert.False((await service.SetManagerAsync(team.Id, FakeRidingTeams.Me, false, default)).People.Single().Manages);
        await service.DeleteAsync(team.Id, default);
        var gone = await Assert.ThrowsAsync<AccessUiException>(() => service.GetAsync(team.Id, default));
        Assert.Equal((404, "RidingTeamNotFound"), (gone.Status, gone.ResourceKey));
        Assert.Equal(3, (await service.PreviewAsync(FakeRidingTeams.RiderInvite, default)).Riders);
        Assert.Equal(FakeRidingTeams.InvitingId, (await service.AcceptAsync(FakeRidingTeams.RiderInvite, default)).Id);
        api.Refuse = new(409, AccessProblemCodes.LastTeamManager);
        Assert.Equal("RidingTeamLastManager", (await Assert.ThrowsAsync<AccessUiException>(() => service.RemoveAsync(FakeRidingTeams.ManagedId, FakeRidingTeams.Me, default))).ResourceKey);
        await service.RemoveAsync(FakeRidingTeams.ManagedId, FakeRidingTeams.Ida, default);
    }

    private static DisplayAdministrationTests.PageHarness<T> Page<T>(FakeRidingTeams api, Dictionary<string, object?>? parameters = null) where T : IComponent =>
        new(new FakeDisplaysAdministration(), parameters, null, services => services.AddSingleton<IRidingTeamsService>(api)
            .AddSingleton(PlatformServiceTests.TestProxy.Create<IDialogService>((method, _) =>
                method.Name == nameof(IDialogService.ShowMessageBoxAsync) ? (bool?)true : throw new NotSupportedException(method.Name))));

    private static DisplayAdministrationTests.PageHarness<Team> TeamPage(FakeRidingTeams api, Guid id) => Page<Team>(api, new() { [nameof(Team.TeamId)] = id });
    private static DisplayAdministrationTests.PageHarness<JoinTeam> Join(FakeRidingTeams api, string token) => Page<JoinTeam>(api, new() { [nameof(JoinTeam.Token)] = token });
}

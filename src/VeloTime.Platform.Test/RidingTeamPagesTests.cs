using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Layout;
using VeloTime.WebUI.Mud.Client.Pages.Me;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Endpoints;
using VeloTime.WebUI.Mud.Services;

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
        Assert.True((await service.SharePowerAsync(team.Id, true, default)).People.Single().SharesPower);
        await service.DeleteAsync(team.Id, default);
        var gone = await Assert.ThrowsAsync<AccessUiException>(() => service.GetAsync(team.Id, default));
        Assert.Equal((404, "RidingTeamNotFound"), (gone.Status, gone.ResourceKey));
        Assert.Equal(3, (await service.PreviewAsync(FakeRidingTeams.RiderInvite, default)).Riders);
        Assert.Equal(FakeRidingTeams.InvitingId, (await service.AcceptAsync(FakeRidingTeams.RiderInvite, default)).Id);
        api.Refuse = new(409, AccessProblemCodes.LastTeamManager);
        Assert.Equal("RidingTeamLastManager", (await Assert.ThrowsAsync<AccessUiException>(() => service.RemoveAsync(FakeRidingTeams.ManagedId, FakeRidingTeams.Me, default))).ResourceKey);
        await service.RemoveAsync(FakeRidingTeams.ManagedId, FakeRidingTeams.Ida, default);
    }

    [Fact]
    public async Task TheTeamPageListsWhatWasRiddenTogetherFourWeeksAtATime()
    {
        var efforts = new FakeTeamEfforts();
        await using var test = Page<Team>(new(), new() { [nameof(Team.TeamId)] = FakeRidingTeams.ManagedId }, efforts);
        await test.Run(() =>
        {
            Assert.Equal(3, test.Html.Split("data-testid=\"team-effort\"").Length - 1);
            Assert.Contains(WebUtility.HtmlEncode(TeamEffortRoutes.Page(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000)), test.Html);
            Assert.Contains("4:18.35", test.Html);
            Assert.Contains("Ida, Jonas, Kari, Unnamed", test.Html);
            Assert.Equal(["list 28"], efforts.Calls);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ThePacingPageShowsTheTimeTheTurnsAndTheRiders()
    {
        await using var test = Effort(new());
        await test.Run(() =>
        {
            Assert.Contains("4,000 m together", test.Html);
            Assert.Contains("4:18.26", test.Html);
            Assert.Contains("to the third over the finish", test.Html);
            Assert.Equal(7, test.Html.Split("data-testid=\"team-effort-turn\"").Length - 1);
            Assert.Equal(4, test.Html.Split("data-testid=\"team-effort-rider\"").Length - 1);
            Assert.Contains("Left the line at 2,750 m", test.Html);
            Assert.Contains("Missed by one loop", test.Html);
            Assert.Contains("Back on", test.Html);
            Assert.Contains("MET Norway", test.Html);
            Assert.DoesNotContain("team-effort-notice", test.Html);
            // The start can only move later, and the chosen distance is marked.
            Assert.Contains(WebUtility.HtmlEncode(TeamEffortRoutes.Page(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start.AddSeconds(16), 4000)), test.Html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(test.Html, "aria-current=\"true\""));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task PowerShowsInFrontAndBehindForThoseWhoHaveIt()
    {
        await using var test = Effort(new() { Power = true });
        await test.Run(() =>
        {
            var text = WebUtility.HtmlDecode(test.Html);
            Assert.Equal(2, text.Split("data-testid=\"team-effort-power-rider\"").Length - 1);
            Assert.Contains("463 W", text);
            Assert.Contains("318 W", text);
            Assert.Contains("−31%", text);
            Assert.Contains("Place 4", text);
            Assert.Contains("456 W", text); // A turn.
            // Kari's own, which the team does not see; and Jonas's on the device's clock.
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "Only you see this"));
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "own clock"));
            Assert.Contains("team-effort-power-share", text);
            return Task.CompletedTask;
        });
        await using var without = Effort(new());
        await without.Run(() => { Assert.DoesNotContain("team-effort-power", without.Html); return Task.CompletedTask; });
    }

    [Fact]
    public async Task OnlyRidersChooseToShareTheirPower()
    {
        var api = new FakeRidingTeams();
        await using var test = TeamPage(api, FakeRidingTeams.ManagedId);
        await test.Run(async () =>
        {
            Assert.Contains("Share my power with the team", test.Html);
            Assert.DoesNotContain("data-state=\"power\"", test.Html);
            await test.Invoke("SharePower", true);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(test.Html, "data-state=\"power\""));
            await test.Invoke("SharePower", false);
            Assert.DoesNotContain("data-state=\"power\"", test.Html);
            Assert.Equal(["power True", "power False"], api.Calls);
        });
        await using var coach = TeamPage(new(), FakeRidingTeams.CoachedId);
        await coach.Run(() => { Assert.DoesNotContain("Share my power", coach.Html); return Task.CompletedTask; });
    }

    [Fact]
    public async Task ARefusedChoiceLeavesTheSwitchAsItIsSaved()
    {
        var (api, created) = (new FakeRidingTeams(), new Created());
        await api.SharePowerAsync(FakeRidingTeams.ManagedId, true, default);
        await using var test = Page<Team>(api, new() { [nameof(Team.TeamId)] = FakeRidingTeams.ManagedId }, activator: created);
        await test.Run(async () =>
        {
            Assert.True(await SwitchAsync(true));
            api.Refuse = new(503, "unavailable");
            Assert.True(await SwitchAsync(false)); // Refused: the team still sees the power.
            Assert.False(await SwitchAsync(false));
        });

        async Task<bool> SwitchAsync(bool on)
        {
            var shown = created.All.OfType<MudSwitch<bool>>().Last();
            await (Task)typeof(MudSwitch<bool>).GetMethod("OnChange", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(shown, [new ChangeEventArgs { Value = on }])!;
            await test.Invoke("StateHasChanged");
            return System.Text.RegularExpressions.Regex.IsMatch(test.Html, "riding-team-power\"[^>]*aria-checked=\"true\"");
        }
    }

    [Fact]
    public async Task AStandingLapStaysOutOfTheAverageAndLongLoopsSayNothingAboutChanges()
    {
        await using var flying = Effort(new());
        await using var standing = Effort(new() { Standing = true, HalfLaps = false });
        await standing.Run(() =>
        {
            // The opening lap is five seconds slower than in the flying effort; the slowest counted lap is the same.
            Assert.Contains("without the opening lap", standing.Html);
            Assert.Contains("looks like a standing start", standing.Html);
            Assert.Contains("15.82–16.35", WebUtility.HtmlDecode(standing.Html));
            Assert.Contains("in the team, or doesn", standing.Html);
            Assert.Contains("what a change cost", WebUtility.HtmlDecode(standing.Html));
            Assert.DoesNotContain("Plus is speed lost", standing.Html);
            return Task.CompletedTask;
        });
        await flying.Run(() => { Assert.Contains("15.82–16.35", WebUtility.HtmlDecode(flying.Html)); return Task.CompletedTask; });
    }

    [Fact]
    public async Task ATargetReplacesTheEvenPace()
    {
        await using var test = Effort(new() { Targets = [new(4000, 256, null), new(3000, 190, null)] });
        await test.Run(() =>
        {
            Assert.Contains("+2.26", WebUtility.HtmlDecode(test.Html));
            Assert.Contains("Target 4:16.00, laps of 16.00", test.Html);
            Assert.Contains("Target 8.00", test.Html);
            Assert.Contains("Change target", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ThePacingPageWorksWithoutTheTargets()
    {
        await using var test = Effort(new() { RefuseTargets = HttpStatusCode.ServiceUnavailable });
        await using var whole = Effort(new(), metres: null);
        await test.Run(() =>
        {
            Assert.Contains("4:18.26", test.Html);
            Assert.DoesNotContain("team-effort-target", test.Html);
            Assert.Contains("team-effort-compare", test.Html);
            return Task.CompletedTask;
        });
        // A target and a comparison are for a distance, not for everything ridden.
        await whole.Run(() =>
        {
            Assert.DoesNotContain("team-effort-target", whole.Html);
            Assert.DoesNotContain("team-effort-compare", whole.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AScheduleHoldsTheOpeningLapOnlyFromAStandingStart()
    {
        var target = new TeamTargetDTO(4000, 262, 22);
        var standing = new TeamSchedule(target, 4000, 250, true);
        Assert.Equal((16, 262, false), (standing.LapSeconds, standing.Seconds, standing.Flying));
        Assert.Null(standing.At(125));
        Assert.Equal((22, 54, 262), (standing.At(250), standing.At(750), standing.At(4000)));
        var flying = new TeamSchedule(target, 4000, 250, false);
        Assert.Equal((16, 256, true), (flying.LapSeconds, flying.Seconds, flying.Flying));
        Assert.Equal(8, flying.At(125));
        // Ten laps of 390 m are short of 4000 m, and the target is scaled to them.
        var odd = new TeamSchedule(new(4000, 400, null), 3900, 390, true);
        Assert.Equal((39, 390), (Math.Round(odd.LapSeconds, 6), Math.Round(odd.Seconds, 6)));
    }

    [Theory]
    [InlineData(4000, 260, null, true)]
    [InlineData(4000, 260, 22d, true)]
    [InlineData(4000, 100, null, false)]
    [InlineData(4000, 900, null, false)]
    [InlineData(4000, 260, 2d, false)]
    [InlineData(4000, 260, 140d, false)]
    [InlineData(5000, 330, null, false)]
    [InlineData(4000, 0, null, false)]
    public void ATargetIsSomethingATeamCanRide(int metres, double seconds, double? opening, bool possible) =>
        Assert.Equal(possible, TeamEffortLimits.IsTarget(metres, seconds, opening));

    [Fact]
    public async Task ComparingAsksForTheOtherEffortFirst()
    {
        await using var test = Compare(new());
        await test.Run(() =>
        {
            // Not the effort itself, nor the one that is too short.
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(test.Html, "data-testid=\"team-effort\""));
            Assert.Contains(WebUtility.HtmlEncode(TeamEffortRoutes.Compare(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000, FakeTeamEfforts.Start.AddDays(-7))), test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task TwoEffortsAreComparedLapByLap()
    {
        await using var test = Compare(new(), FakeTeamEfforts.Start.AddDays(-7));
        await test.Run(() =>
        {
            Assert.Contains("4:24.28", test.Html);
            // 32 half laps, each 0.25 s slower at first and 0.126 s at the end.
            Assert.Contains("−6.02", WebUtility.HtmlDecode(test.Html));
            Assert.Contains("−0.017", WebUtility.HtmlDecode(test.Html));
            Assert.Contains("team-comparison-chart", test.Html);
            var laps = test.Html[test.Html.IndexOf("team-compare-laps", StringComparison.Ordinal)..];
            Assert.Equal(16, laps[..laps.IndexOf("</table>", StringComparison.Ordinal)].Split("<tr").Length - 2);
            Assert.DoesNotContain("team-compare-note", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task LapsOfAnotherLengthAreNotCompared()
    {
        await using var test = Compare(new() { OtherLap = 200, Standing = true }, FakeTeamEfforts.Start.AddDays(-7));
        await test.Run(() =>
        {
            Assert.Contains("The laps are not the same length", test.Html);
            Assert.Contains("looks like a standing start and the other does not", test.Html);
            Assert.DoesNotContain("team-compare-pace", test.Html);
            Assert.Contains("team-compare-turns", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ATimeOverAnotherDistanceGetsNoDifference()
    {
        await using var test = Compare(new() { OtherLap = 390, OtherMetres = 3900 }, FakeTeamEfforts.Start.AddDays(-7));
        await test.Run(() =>
        {
            Assert.Contains("3,900 m", test.Html);
            Assert.Contains("4:24.28", test.Html);
            Assert.DoesNotContain("−6.02", WebUtility.HtmlDecode(test.Html));
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(22d, false)]
    public async Task AnOpeningLapNeedsToKnowHowTheEffortStarted(double? opening, bool compared)
    {
        await using var test = Effort(new() { OpeningTimed = false, Targets = [new(4000, 262, opening)] });
        await test.Run(() =>
        {
            Assert.Equal(!compared, test.Html.Contains("does not tell whether this was a standing start"));
            Assert.Equal(compared, test.Html.Contains("Target 4:22.00"));
            Assert.DoesNotContain("flying start", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task AnAddressWithoutAnEffortOffersNothingForTheOneBefore()
    {
        await using var test = Effort(new());
        await test.Run(async () =>
        {
            Assert.Contains("team-effort-compare", test.Html);
            test.Set("StartQuery", "2020-01-01T00:00:00Z");
            await test.Invoke("OnParametersSetAsync");
            Assert.Contains("No effort here", test.Html);
            Assert.DoesNotContain("team-effort-compare", test.Html);
            Assert.DoesNotContain("team-effort-target-edit", test.Html);
        });
    }

    [Fact]
    public async Task AComparisonWithNothingSaysSo()
    {
        await using var test = Compare(new(), FakeTeamEfforts.Start.AddDays(-30));
        await test.Run(() => { Assert.Contains("No effort here", test.Html); return Task.CompletedTask; });
    }

    [Fact]
    public async Task ANamedRideShowsItsNameAndNote()
    {
        var efforts = new FakeTeamEfforts { Written = new("Before the race", "Windy\nand cold") };
        await using var test = Effort(efforts);
        await using var team = Page<Team>(new(), new() { [nameof(Team.TeamId)] = FakeRidingTeams.ManagedId }, efforts);
        await using var compare = Compare(efforts, FakeTeamEfforts.Start.AddDays(-7));
        await test.Run(() =>
        {
            Assert.Contains("Before the race", test.Html);
            Assert.Contains("4,000 m", test.Html);
            Assert.Contains("Windy", test.Html);
            Assert.Contains(WebUtility.HtmlEncode(TeamEffortRoutes.CsvUrl(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000)), test.Html);
            return Task.CompletedTask;
        });
        await team.Run(() => { Assert.Contains("Before the race", team.Html); return Task.CompletedTask; });
        await compare.Run(() => { Assert.Contains("Before the race", compare.Html); return Task.CompletedTask; });
    }

    [Fact]
    public async Task TheTrendReadsHalfAYearFourWeeksAtATime()
    {
        var efforts = new FakeTeamEfforts { Targets = [new(4000, 256, null)] };
        await using var test = Trend(efforts);
        await test.Run(async () =>
        {
            Assert.Equal(Enumerable.Repeat("list 28 4000", 6), efforts.Calls);
            Assert.Equal(14, test.Html.Split("class=\"vt-trend-dot").Length - 1);
            Assert.Equal(14, test.Html.Split("data-testid=\"team-trend-ride\"").Length - 1);
            Assert.Contains("Before the championship", test.Html);
            Assert.Contains("+2.26", WebUtility.HtmlDecode(test.Html));
            await test.Invoke("Further");
            Assert.Equal(12, efforts.Calls.Count);
        });
    }

    [Fact]
    public async Task ATrendWithTooManyRidesInFourWeeksReadsThemInHalves()
    {
        var efforts = new FakeTeamEfforts { Most = 1 };
        await using var test = Trend(efforts);
        await test.Run(() =>
        {
            Assert.Contains("list 14 4000", efforts.Calls);
            Assert.Equal(14, test.Html.Split("data-testid=\"team-trend-ride\"").Length - 1);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void TheCsvPairsALoopALittleOffHalfwayWithItsPass()
    {
        var rider = Guid.NewGuid();
        var effort = new FakeTeamEfforts().GetAsync(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000).Result with
        {
            Marks = [new(0, 0, null, null), new(125, 8, null, 8)],
            Passes = [new(126.8, 8, [new(rider, TeamPlaceStates.InLine, null)])]
        };
        Assert.Contains("\r\n126.8,", TeamEffortCsv.Write(effort, new(Guid.NewGuid(), "Team", FakeTeamEfforts.Start, RidingTeamRoles.Rider, true, [], null, null)));
        Assert.Contains(",8,,8,1,", TeamEffortCsv.Write(effort, new(Guid.NewGuid(), "Team", FakeTeamEfforts.Start, RidingTeamRoles.Rider, true, [], null, null)));
    }

    [Fact]
    public async Task ATrendThatFailsHalfwayKeepsWhatItReadAndGoesOnFromThere()
    {
        var efforts = new FakeTeamEfforts { FailAfter = 2 };
        await using var test = Trend(efforts);
        await test.Run(async () =>
        {
            Assert.Contains("team-trend-partial", test.Html);
            Assert.Contains("team-trend-chart", test.Html);
            efforts.FailAfter = null;
            await test.Invoke("Load");
            Assert.DoesNotContain("team-trend-partial", test.Html);
            Assert.Equal(3 + 4, efforts.Calls.Count);
        });
    }

    [Fact]
    public async Task ASessionLinksToWhatTheRiderRodeWithTheirTeams()
    {
        await using var test = Page<SessionTeamEfforts>(new(), Session());
        await test.Run(() =>
        {
            Assert.Contains(WebUtility.HtmlEncode(TeamEffortRoutes.Page(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000)), test.Html);
            Assert.Contains("4:18.35", test.Html);
            return Task.CompletedTask;
        });
        // It is an extra: a session is shown without it.
        await using var refused = Page<SessionTeamEfforts>(new(), Session(), new FakeTeamEfforts { Refuse = HttpStatusCode.ServiceUnavailable });
        await refused.Run(() => { Assert.DoesNotContain("session-team-efforts", refused.Html); return Task.CompletedTask; });

        static Dictionary<string, object?> Session() => new() { ["Start"] = FakeTeamEfforts.Start, ["End"] = FakeTeamEfforts.Start.AddHours(1) };
    }

    private static DisplayAdministrationTests.PageHarness<TeamTrend> Trend(FakeTeamEfforts efforts) =>
        Page<TeamTrend>(new(), new() { [nameof(TeamTrend.TeamId)] = FakeRidingTeams.ManagedId }, efforts, TeamEffortRoutes.Trend(FakeRidingTeams.ManagedId, 4000));

    [Theory]
    [InlineData("nonsense", 4000)]
    [InlineData("2020-01-01T00:00:00Z", 4000)]
    [InlineData(null, 1234)]
    public async Task AnEffortThatIsNotThereSaysSo(string? start, int metres)
    {
        await using var test = Effort(new(), start ?? FakeTeamEfforts.Start.ToString("O"), metres);
        await test.Run(() => { Assert.Contains("No effort here", test.Html); return Task.CompletedTask; });
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "No effort here")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "The effort could not be loaded.")]
    public async Task ThePacingPageTellsAMissingEffortFromAFailure(HttpStatusCode status, string text)
    {
        await using var test = Effort(new() { Refuse = status });
        await test.Run(() => { Assert.Contains(text, test.Html); return Task.CompletedTask; });
    }

    [Fact]
    public async Task TheEffortsBffNeedsASignInAndServesTheWebAssemblyTransport()
    {
        var api = new FakeTeamEfforts();
        await using var app = await DisplayAdministrationTests.Bff<ITeamEffortsService>(api, a => a.MapGroup("/api").MapRiderSessionEndpoints(),
            services => services.AddSingleton<IRidingTeamsService>(new FakeRidingTeams()));
        var browser = new DisplayAdministrationTests.Browser(app.GetTestClient());
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.Contains("/teams/")).ToList();
        Assert.Equal(7, routes.Count);
        Assert.All(routes, route => Assert.NotNull(route.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>()));
        await browser.SignIn("none");
        var service = new TeamEffortsHttpService(new HttpClient(new ChallengeAdministrationTests.ThroughBrowser(browser)) { BaseAddress = new("https://ui.invalid/") });
        Assert.Equal(3, (await service.ListAsync(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start.AddDays(-20), FakeTeamEfforts.Start.AddDays(1))).Efforts.Count);
        var effort = await service.GetAsync(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000);
        Assert.Equal((7, 33), (effort.Turns.Count, effort.Passes.Count));
        Assert.Equal(5250, (await service.GetAsync(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, null)).DistanceMetres);
        using (var detail = await browser.Send(HttpMethod.Get, TeamEffortRoutes.Url(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000)))
            Assert.Equal("no-store", detail.Headers.CacheControl?.ToString());
        using (var targets = await browser.Send(HttpMethod.Get, TeamEffortRoutes.TargetsUrl(FakeRidingTeams.ManagedId)))
            Assert.Equal("no-store", targets.Headers.CacheControl?.ToString());
        using (var csv = await browser.Send(HttpMethod.Get, TeamEffortRoutes.CsvUrl(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000)))
        {
            Assert.Equal(("text/csv", "no-store"), (csv.Content.Headers.ContentType?.MediaType, csv.Headers.CacheControl?.ToString()));
            Assert.EndsWith("-4000m.csv", csv.Content.Headers.ContentDisposition?.FileName);
            var lines = (await csv.Content.ReadAsStringAsync()).Split("\r\n");
            Assert.Equal(TeamEffortCsv.Header, lines[0]);
            Assert.Equal(1 + 33 * 4 + 1, lines.Length);
            Assert.Matches("^0,[^,]+Z,0,,,1,Kari Nordmann,InLine,,0$", lines[1]);
            // The third in the line is behind by both gaps.
            Assert.Matches(",3,Jonas Lie,InLine,0.16,0.3$", lines[3]);
            // A rider the loop missed has no times.
            Assert.Matches("^1125,,,,,,Ida Berg,NotTimed,,$", Assert.Single(lines, l => l.Contains("NotTimed")));
            // Somebody was in front of the first the loop read, so nobody has a place there.
            Assert.All(lines.Where(l => l.StartsWith("1125,")), l => Assert.Matches("^1125,,,,,,[^,]+,[A-Za-z]+,[^,]*,$", l));
        }
        Assert.Equal(new("Final", "Fast"), await service.SaveNoteAsync(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000, new("Final", "Fast")));
        Assert.Equal("Final", (await service.GetAsync(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000)).Name);
        Assert.Single((await service.ListAsync(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, FakeTeamEfforts.Start.AddDays(1), 4000)).Efforts);
        Assert.Equal(new(4000, 260, 21.5), await service.SaveTargetAsync(FakeRidingTeams.ManagedId, 4000, new(260, 21.5)));
        Assert.Equal([new(4000, 260, 21.5)], await service.TargetsAsync(FakeRidingTeams.ManagedId));
        await service.DeleteTargetAsync(FakeRidingTeams.ManagedId, 4000);
        Assert.Empty(api.Targets);
    }

    private static DisplayAdministrationTests.PageHarness<TeamEffort> Effort(FakeTeamEfforts efforts, string? start = null, int? metres = 4000) =>
        Page<TeamEffort>(new(), new() { [nameof(TeamEffort.TeamId)] = FakeRidingTeams.ManagedId }, efforts,
            $"me/teams/{FakeRidingTeams.ManagedId}/efforts?start={Uri.EscapeDataString(start ?? FakeTeamEfforts.Start.ToString("O"))}{(metres is { } m ? $"&metres={m}" : "")}");

    private static DisplayAdministrationTests.PageHarness<TeamEffortCompare> Compare(FakeTeamEfforts efforts, DateTimeOffset? other = null) =>
        Page<TeamEffortCompare>(new(), new() { [nameof(TeamEffortCompare.TeamId)] = FakeRidingTeams.ManagedId }, efforts,
            TeamEffortRoutes.Compare(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, 4000, other));

    private sealed class At : NavigationManager
    {
        public At(string path) => Initialize("http://localhost/", $"http://localhost/{path}");
        protected override void NavigateToCore(string uri, NavigationOptions options) => Uri = ToAbsoluteUri(uri).ToString();
    }

    private static DisplayAdministrationTests.PageHarness<T> Page<T>(FakeRidingTeams api, Dictionary<string, object?>? parameters = null, FakeTeamEfforts? efforts = null, string path = "", IComponentActivator? activator = null) where T : IComponent =>
        new(new FakeDisplaysAdministration(), parameters, null, services => services.AddSingleton<IRidingTeamsService>(api).AddSingleton<ITeamEffortsService>(efforts ?? new FakeTeamEfforts())
            .AddSingleton(activator ?? new Created()).AddSingleton<NavigationManager>(new At(path)).AddSupplyValueFromQueryProvider()
            .AddSingleton(PlatformServiceTests.TestProxy.Create<IDialogService>((method, _) =>
                method.Name == nameof(IDialogService.ShowMessageBoxAsync) ? (bool?)true : throw new NotSupportedException(method.Name))));

    /// <summary>Keeps the components of a page, to act on them as a browser would.</summary>
    private sealed class Created : IComponentActivator
    {
        public List<IComponent> All { get; } = [];
        public IComponent CreateInstance(Type type) { var made = (IComponent)Activator.CreateInstance(type)!; All.Add(made); return made; }
    }

    private static DisplayAdministrationTests.PageHarness<Team> TeamPage(FakeRidingTeams api, Guid id) => Page<Team>(api, new() { [nameof(Team.TeamId)] = id });
    private static DisplayAdministrationTests.PageHarness<JoinTeam> Join(FakeRidingTeams api, string token) => Page<JoinTeam>(api, new() { [nameof(JoinTeam.Token)] = token });
}

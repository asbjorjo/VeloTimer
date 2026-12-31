using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Endpoints;

namespace VeloTime.Platform.Test;

/// <summary>A team's effort while it is ridden (docs/team-pursuit-plan.md "Live"): what the board shows, and the BFF route.</summary>
public sealed class TeamLivePageTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);
    private static readonly TeamTargetDTO Even = new(4000, 256, null), Standing = new(4000, 262, 22);

    [Fact]
    public async Task TheBoardShowsTheLapTheTargetTheLineAndTheTurnsUnderWay()
    {
        var effort = FakeTeamLive.At(8, Start);
        await using var test = Board(effort, Even);
        await test.Run(() =>
        {
            var html = WebUtility.HtmlDecode(test.Html);
            // 64.30 s at 1000 m, where the target is 64.
            Assert.Contains("+0.30", html);
            Assert.Contains("vt-tone-warning", html);
            Assert.Contains("16.14", html);
            Assert.Contains("Half lap 8.02 · Target 16.00", html);
            Assert.Contains("12 laps to go", html);
            Assert.Contains("Last reading 5 s ago", html);
            Assert.Equal(4, html.Split("data-testid=\"team-live-lap-row\"").Length - 1);
            Assert.Equal(2, html.Split("data-testid=\"team-live-turn\"").Length - 1);
            // The rider in front now is first in both.
            Assert.True(html.IndexOf("Ida Berg", StringComparison.Ordinal) < html.IndexOf("Kari Nordmann", StringComparison.Ordinal));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task AtTheFinishTheTeamTimeCountsAgainstTheTarget()
    {
        var effort = FakeTeamLive.At(32, Start);
        await using var test = Board(effort, Even);
        await test.Run(() =>
        {
            var html = WebUtility.HtmlDecode(test.Html);
            Assert.Contains("data-finished=\"true\"", html);
            Assert.Contains(TeamLivePace.Against(effort, new(Even, 4000, 250, false))!.Value.ToString("+0.00", System.Globalization.CultureInfo.InvariantCulture), html);
            Assert.DoesNotContain("team-live-lap\"", html);
            Assert.Contains("Finished", html);
            return Task.CompletedTask;
        });
        // The front is over the line, the third rider is still to be read.
        await using var coming = Board(effort with { Seconds = null }, Even);
        await coming.Run(() => { Assert.Contains("Waiting for the rider who decides the time", coming.Html); return Task.CompletedTask; });
        await using var missed = Board(effort with { Seconds = null }, Even, 60);
        await missed.Run(() => { Assert.Contains("A loop missed a rider", missed.Html); return Task.CompletedTask; });
    }

    [Fact]
    public async Task WithoutATargetTheBoardStillWorks()
    {
        await using var test = Board(FakeTeamLive.At(0, Start), null);
        await test.Run(() =>
        {
            Assert.Contains("No target set", test.Html);
            Assert.Contains("16 laps to go", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void TheTargetFitsTheStartOnceTheOpeningLapIsRidden()
    {
        Assert.Null(TeamLivePace.Schedule(FakeTeamLive.At(1, Start, standing: true), Standing));
        // The first lap, 21.25 s, is far slower than the 16 s laps of the target.
        var opening = FakeTeamLive.At(2, Start, standing: true);
        Assert.False(opening.Standing);
        Assert.False(TeamLivePace.Schedule(opening, Standing)!.Flying);
        Assert.Equal(-0.75, TeamLivePace.Against(opening, TeamLivePace.Schedule(opening, Standing))!.Value, 3);
        // Rolling before the start, or a first lap like the others.
        Assert.True(TeamLivePace.Schedule(FakeTeamLive.At(1, Start, rolling: true), Standing)!.Flying);
        Assert.True(TeamLivePace.Schedule(FakeTeamLive.At(2, Start), Standing)!.Flying);
        Assert.Null(TeamLivePace.Against(FakeTeamLive.At(0, Start), new(Even, 4000, 250, false)));
    }

    [Fact]
    public async Task AMissedOpeningLapSaysThatTheStartIsUnknown()
    {
        var effort = FakeTeamLive.At(6, Start);
        effort = effort with { Marks = effort.Marks.Select(m => m.DistanceMetres <= 250 ? m with { LapSeconds = null } : m).ToList() };
        Assert.True(TeamLivePace.IsStartUnknown(effort));
        Assert.False(TeamLivePace.IsStartUnknown(FakeTeamLive.At(1, Start)));
        Assert.False(TeamLivePace.IsStartUnknown(FakeTeamLive.At(6, Start)));
        await using var test = Board(effort, Standing);
        await test.Run(() => { Assert.Contains("does not tell whether this was a standing start", test.Html); return Task.CompletedTask; });
    }

    [Fact]
    public void TheCoachStaysWithTheGroupTheyFollow()
    {
        var (first, second) = (FakeTeamLive.At(4, Start), FakeTeamLive.At(4, Start));
        first = first with { Line = first.Line.Take(2).ToList() };
        second = second with { Line = second.Line.Skip(2).ToList() };
        Assert.Same(first, TeamLivePace.Pick([first, second], []));
        Assert.Same(second, TeamLivePace.Pick([first, second], [second.Line[0].Rider]));
        Assert.Null(TeamLivePace.Pick([], []));
        var (a, b) = (first.Line.Select(p => p.Rider).ToList(), second.Line.Select(p => p.Rider).ToList());
        Assert.Equal(a, TeamLivePace.Follow([first], [], started: false));
        Assert.Empty(TeamLivePace.Follow([first, second], [], started: false));
        // Theirs is gone for a while: the other one shows and is not followed, unless the coach starts it.
        Assert.Equal(a, TeamLivePace.Follow([second], a, started: false));
        Assert.Equal(b, TeamLivePace.Follow([second], a, started: true));
        Assert.Equal(b, TeamLivePace.Follow([first, second], b, started: true));
        Assert.Equal(a, TeamLivePace.Follow([], a, started: true));
        // Somebody left the group.
        Assert.Equal([a[0]], TeamLivePace.Follow([first with { Line = first.Line.Take(1).ToList() }], a, started: false));
        Assert.False(TeamLivePace.HasStopped(first, first.LastPass.AddSeconds(30)));
        Assert.True(TeamLivePace.HasStopped(first, first.LastPass.AddSeconds(95)));
    }

    [Fact]
    public async Task TheBffRelaysTheStreamToSignedInUsersAndPassesTheRefusalOn()
    {
        var live = new Stream();
        await using var app = await DisplayAdministrationTests.Bff<IRiderLiveService>(live, a => a.MapGroup("/api").MapRiderSessionEndpoints());
        var route = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Single(e => e.RoutePattern.RawText!.EndsWith("/teams/{teamId:guid}/live", StringComparison.Ordinal));
        Assert.NotNull(route.Metadata.GetMetadata<IAuthorizeData>());
        var browser = new DisplayAdministrationTests.Browser(app.GetTestClient());
        await browser.SignIn("none");
        var path = "/api/" + TeamLiveRoutes.Path(FakeRidingTeams.ManagedId, 3000, Start.AddMilliseconds(12));
        using (var response = await browser.Send(HttpMethod.Get, path))
        {
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Contains("event: team", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal((FakeRidingTeams.ManagedId, 3000, Start.AddMilliseconds(12)), live.Asked);
        live.Refuse = HttpStatusCode.NotFound;
        using var refused = await browser.Send(HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    private sealed class Stream : IRiderLiveService
    {
        public (Guid, int, DateTimeOffset?) Asked { get; private set; }
        public HttpStatusCode? Refuse { get; set; }
        public Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(Guid? riderId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IAsyncEnumerable<RiderLiveMessage>> OpenSquadAsync(IReadOnlyList<Guid> riderIds, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IAsyncEnumerable<RiderLiveMessage>> OpenTeamAsync(Guid teamId, int metres, DateTimeOffset? start, CancellationToken cancellationToken)
        {
            Asked = (teamId, metres, start);
            return Refuse is { } status ? Task.FromException<IAsyncEnumerable<RiderLiveMessage>>(new HttpRequestException("Refused.", null, status)) : Task.FromResult(new[] { FakeTeamLive.Message() }.ToAsyncEnumerable());
        }
    }

    private static DisplayAdministrationTests.PageHarness<TeamLiveBoard> Board(TeamLiveEffortDTO effort, TeamTargetDTO? target, int secondsAgo = 5) => new(new FakeDisplaysAdministration(), new()
    {
        [nameof(TeamLiveBoard.Effort)] = effort, [nameof(TeamLiveBoard.Target)] = target, [nameof(TeamLiveBoard.Now)] = effort.LastPass.AddSeconds(secondsAgo),
        [nameof(TeamLiveBoard.Names)] = new TeamRiderNames(new FakeRidingTeams().GetAsync(FakeRidingTeams.ManagedId, default).Result, "Unnamed")
    });
}

using System.Net;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Api.Live;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>A riding team's effort while it is ridden (api/team-efforts-contract.md "Live").</summary>
public sealed class TeamLiveEndpointTests : IAsyncLifetime
{
    private const double Lap = 16, Gap = 0.15;
    private static readonly DateTimeOffset LongAgo = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly Guid anna = Guid.NewGuid(), ben = Guid.NewGuid(), cleo = Guid.NewGuid(), coach = Guid.NewGuid(), team = Guid.NewGuid(), facility = Guid.NewGuid();
    private readonly Guid[] points = [Guid.NewGuid(), Guid.NewGuid()];
    // Whole seconds: PostgreSQL keeps microseconds, not ticks.
    private readonly DateTime start = new(DateTime.UtcNow.AddMinutes(-6).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    private readonly Teams teams = new();
    private readonly StatisticsApiFactory factory;

    public TeamLiveEndpointTests()
    {
        teams.People = [Person(anna), Person(ben), Person(cleo), Person(coach) with { Role = RidingTeamRoles.Coach }];
        factory = new()
        {
            ConfigureAdditionalServices = services =>
            {
                services.AddSingleton<IRidingTeamReader>(teams);
                services.Configure<RiderLiveOptions>(o =>
                    (o.HeartbeatInterval, o.CoalesceDelay, o.TeamRecheckInterval, o.MaxCoachStreamsPerUser) = (TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.FromSeconds(1), 1));
            }
        };
    }

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();
    public async Task DisposeAsync() => await factory.DisposeAsync();

    private sealed class Teams : IRidingTeamReader
    {
        public volatile List<RidingTeamPersonDTO>? People = [];
        public volatile Exception? Failure;
        /// <summary>Access hangs until the caller gives up.</summary>
        public volatile bool Hangs;
        public volatile int GaveUp;
        public async Task<RidingTeamDTO?> GetAsync(Guid teamId, CancellationToken cancellationToken)
        {
            try { if (Hangs) await Task.Delay(Timeout.Infinite, cancellationToken); }
            finally { if (Hangs) GaveUp++; }
            return await AnswerAsync(teamId);
        }

        private Task<RidingTeamDTO?> AnswerAsync(Guid teamId) => Failure is { } failure ? throw failure
            : Task.FromResult(People is { } people ? new RidingTeamDTO(teamId, "Team", LongAgo, RidingTeamRoles.Coach, false, people, null, null) : null);
    }

    private static RidingTeamPersonDTO Person(Guid id) => new(id, "Name", RidingTeamRoles.Rider, false, LongAgo, null, false);

    [Fact]
    public async Task The_coach_follows_an_effort_from_loop_to_loop_until_it_is_ridden()
    {
        // Two laps in: Anna leads. The coach holds no grant on anyone.
        var sessions = await RideAsync([anna, ben, cleo], 0, 4);
        await using var events = await OpenAsync("?metres=1000");
        var effort = Assert.Single((await TeamAsync(events)).Efforts);
        Assert.Equal((facility, 250, 1000, 500, false, null), (effort.FacilityId, effort.LapMetres, effort.DistanceMetres, effort.RiddenMetres, effort.Finished, effort.Seconds));
        Assert.Equal((start, false, null), (effort.Start.UtcDateTime, effort.Rolling, effort.Earlier));
        Assert.Equal([Lap, Lap], effort.Marks.Where(m => m.DistanceMetres is 250 or 500).Select(m => Math.Round(m.LapSeconds!.Value, 3)));
        Assert.Equal([anna, ben, cleo], effort.Line.Select(p => p.Rider));

        await RideAsync([anna, ben, cleo], 5, 9, sessions);
        Hint(ben);
        effort = Assert.Single((await TeamAsync(events)).Efforts);
        // The time is the third rider's, and what they ride after the finish is not in it.
        Assert.Equal((true, 1000, 3), (effort.Finished, effort.RiddenMetres, effort.TimedRider));
        Assert.Equal(4 * Lap + 2 * Gap, effort.Seconds!.Value, 3);
        Assert.Equal([(anna, 0, 1000)], effort.Turns.Select(t => (t.Rider, t.StartMetres, t.DistanceMetres)));
    }

    [Fact]
    public async Task A_loop_that_is_still_being_read_shows_no_wrong_leader()
    {
        var sessions = await RideAsync([anna, ben, cleo], 0, 6);
        // The times of the riders behind came first.
        await RideAsync([anna, ben, cleo], 7, 7, sessions, only: [ben, cleo]);
        await using var events = await OpenAsync();
        var effort = Assert.Single((await TeamAsync(events)).Efforts);
        Assert.Null(effort.Marks[^1].Seconds);
        Assert.Equal(anna, Assert.Single(effort.Turns).Rider);
        Assert.Equal([anna, ben, cleo], effort.Line.Select(p => p.Rider));

        await RideAsync([anna, ben, cleo], 7, 7, sessions, only: [anna]);
        Hint(anna);
        Assert.Equal(7 * Lap / 2, Assert.Single((await TeamAsync(events)).Efforts).Marks[^1].Seconds!.Value, 3);
    }

    [Fact]
    public async Task The_coach_can_start_the_effort_at_another_loop_or_wait_for_the_next()
    {
        await RideAsync([anna, ben, cleo], 0, 20);
        // Tapped a little late, four laps in.
        var effort = Assert.Single((await FirstAsync($"?start={start.AddSeconds(4 * Lap + 1):O}")).Efforts);
        Assert.Equal((start.AddSeconds(4 * Lap), true, 1500), (effort.Start.UtcDateTime, effort.Rolling, effort.RiddenMetres));
        Assert.Equal((start.AddSeconds(3.5 * Lap), start.AddSeconds(4.5 * Lap)), (effort.Earlier!.Value.UtcDateTime, effort.Later!.Value.UtcDateTime));
        // At the last loop nothing is ridden yet.
        effort = Assert.Single((await FirstAsync($"?start={start.AddSeconds(10 * Lap):O}")).Efforts);
        Assert.Equal((0, false, null), (effort.RiddenMetres, effort.Finished, effort.Later));
        // Before the line, and long after it.
        Assert.Equal(start, Assert.Single((await FirstAsync($"?start={start.AddMinutes(-1):O}")).Efforts).Start.UtcDateTime);
        Assert.Empty((await FirstAsync($"?start={start.AddSeconds(10 * Lap + 45):O}")).Efforts);
    }

    [Fact]
    public async Task Riding_apart_or_only_passing_is_not_shown()
    {
        await RideAsync([anna], 0, 12);
        await RideAsync([ben], 0, 12, at: start.AddSeconds(5));
        Assert.Empty((await FirstAsync()).Efforts);
    }

    [Fact]
    public async Task Two_groups_are_two_efforts_and_an_old_one_is_gone()
    {
        var (dina, erik) = (Guid.NewGuid(), Guid.NewGuid());
        teams.People!.AddRange([Person(dina), Person(erik)]);
        await RideAsync([dina, erik], 0, 12, at: start.AddSeconds(6));
        await RideAsync([anna, ben, cleo], 0, 12);
        Assert.Equal([3, 2], (await FirstAsync()).Efforts.Select(e => e.Line.Count));

        teams.People = [Person(dina), Person(coach)];
        Assert.Empty((await FirstAsync()).Efforts);
    }

    [Fact]
    public async Task What_was_ridden_an_hour_ago_is_not_live()
    {
        await RideAsync([anna, ben], 0, 12, at: start.AddHours(-1));
        Assert.Empty((await FirstAsync()).Efforts);
    }

    [Fact]
    public async Task A_facility_can_switch_it_off()
    {
        await RideAsync([anna, ben], 0, 12);
        factory.Visibility.LiveTimingOff[facility] = true;
        var off = await FirstAsync();
        Assert.Empty(off.Efforts);
        Assert.Equal(facility, off.LiveTimingOffFacilityId);
        factory.Visibility.Hide(facility);
        Assert.Null((await FirstAsync()).LiveTimingOffFacilityId);
    }

    [Theory]
    [InlineData("left")]
    [InlineData("rider left")]
    [InlineData("signed out")]
    public async Task The_stream_ends_when_the_sharing_does(string what)
    {
        await RideAsync([anna, ben, cleo], 0, 6);
        await using var events = await OpenAsync();
        await TeamAsync(events);
        if (what == "left") teams.People = null;
        else if (what == "rider left") teams.People = teams.People!.Where(p => p.UserId != cleo).ToList();
        else teams.Failure = new HttpRequestException("expired", null, HttpStatusCode.Unauthorized);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (await events.MoveNextAsync().AsTask().WaitAsync(limit.Token)) Assert.Equal(TeamLiveEvents.Heartbeat, events.Current.EventType);
    }

    [Fact]
    public async Task An_outage_of_access_does_not_end_the_stream()
    {
        await using var events = await OpenAsync();
        await TeamAsync(events);
        teams.Failure = new HttpRequestException("down");
        for (var i = 0; i < 3; i++)
        {
            Assert.True(await events.MoveNextAsync());
            Assert.Equal(TeamLiveEvents.Heartbeat, events.Current.EventType);
        }
    }

    [Fact]
    public async Task A_slow_access_does_not_hold_the_laps_back()
    {
        var sessions = await RideAsync([anna, ben, cleo], 0, 5);
        await using var events = await OpenAsync();
        await TeamAsync(events);
        teams.Hangs = true;
        await RideAsync([anna, ben, cleo], 6, 7, sessions);
        // The question about the team is on its way when the hint comes.
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Hint(anna);
        Assert.Equal(875, Assert.Single((await TeamAsync(events).WaitAsync(TimeSpan.FromSeconds(15))).Efforts).RiddenMetres);
        Assert.True(teams.GaveUp > 0);
    }

    [Fact]
    public async Task A_group_that_is_done_stays_while_another_one_rides()
    {
        var (dina, erik) = (Guid.NewGuid(), Guid.NewGuid());
        teams.People!.AddRange([Person(dina), Person(erik)]);
        await RideAsync([anna, ben, cleo], 0, 8);
        var later = start.AddMinutes(3);
        await RideAsync([dina, erik], 0, 6, at: later);
        var efforts = (await FirstAsync("?metres=1000")).Efforts;
        Assert.Equal([(dina, false), (anna, true)], efforts.Select(e => (e.Line[0].Rider, e.Finished)));

        // Anna rides again: her earlier effort is on the pacing page.
        await RideAsync([anna, dina, erik], 0, 6, at: later.AddMinutes(2));
        Assert.Equal([anna, dina, erik], Assert.Single((await FirstAsync("?metres=1000")).Efforts).Line.Select(p => p.Rider));
    }

    [Fact]
    public async Task A_rider_who_left_before_the_finish_is_not_waited_for()
    {
        // Cleo is read last a half lap before 1000 m; the others ride on.
        var sessions = await RideAsync([anna, ben, cleo], 0, 7);
        await RideAsync([anna, ben], 8, 8, sessions);
        Assert.Equal("NotTimed", Cleo(await FirstAsync("?metres=1000")));
        await RideAsync([anna, ben], 9, 14, sessions);
        Assert.NotEqual("NotTimed", Cleo(await FirstAsync("?metres=1000")));

        string? Cleo(TeamLiveDTO live) => Assert.Single(live.Efforts).Line.SingleOrDefault(p => p.Rider == cleo)?.State;
    }

    [Fact]
    public async Task Others_and_bad_questions_are_refused()
    {
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync("?metres=1234"));
        await using (var events = await OpenAsync())
        {
            await TeamAsync(events);
            Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync());
        }
        teams.Failure = new HttpRequestException("down");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusAsync());
        (teams.Failure, teams.People) = (null, null);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(anonymous: true));

        async Task<HttpStatusCode> StatusAsync(string query = "", bool anonymous = false)
        {
            using var client = Client();
            if (anonymous) client.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");
            using var response = await client.GetAsync(Url(query), HttpCompletionOption.ResponseHeadersRead);
            return response.StatusCode;
        }
    }

    private void Hint(Guid rider) => factory.Services.GetRequiredService<RiderLiveBroker>().Deliver(new(rider, DateTime.UtcNow, facility));
    private string Url(string query) => $"/api/statistics/teams/{team}/live{query}";

    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", coach.ToString());
        return client;
    }

    private async Task<TeamLiveDTO> FirstAsync(string query = "")
    {
        await using var events = await OpenAsync(query);
        return await TeamAsync(events);
    }

    private async Task<Events> OpenAsync(string query = "")
    {
        // One stream each is allowed, and the one before may be closing still.
        for (var i = 0; ; i++)
        {
            var client = Client();
            var response = await client.GetAsync(Url(query), HttpCompletionOption.ResponseHeadersRead);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && i < 100) { client.Dispose(); await Task.Delay(50); continue; }
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return new(client, response, SseParser.Create(await response.Content.ReadAsStreamAsync()).EnumerateAsync().GetAsyncEnumerator());
        }
    }

    private sealed class Events(HttpClient client, HttpResponseMessage response, IAsyncEnumerator<SseItem<string>> items) : IAsyncDisposable
    {
        public SseItem<string> Current => items.Current;
        public ValueTask<bool> MoveNextAsync() => items.MoveNextAsync();
        public async ValueTask DisposeAsync() { response.Dispose(); client.Dispose(); try { await items.DisposeAsync(); } catch (Exception) { } }
    }

    /// <summary>The next state, past heartbeats.</summary>
    private static async Task<TeamLiveDTO> TeamAsync(Events events)
    {
        do Assert.True(await events.MoveNextAsync(), "The stream ended early."); while (events.Current.EventType == TeamLiveEvents.Heartbeat);
        return JsonSerializer.Deserialize<TeamLiveDTO>(events.Current.Data, JsonSerializerOptions.Web)!;
    }

    /// <summary>The riders in a line over two loops half a lap apart, from one half lap to another. Goes on with the sessions given.</summary>
    private async Task<Dictionary<Guid, RidingSession>> RideAsync(Guid[] riders, int from, int to, Dictionary<Guid, RidingSession>? sessions = null, DateTime? at = null, Guid[]? only = null)
    {
        sessions ??= [];
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        foreach (var rider in only ?? riders)
        {
            DateTime Time(int half) => (at ?? start).AddSeconds(half * Lap / 2 + Gap * Array.IndexOf(riders, rider));
            if (!sessions.TryGetValue(rider, out var session))
            {
                sessions[rider] = session = new RidingSession
                {
                    Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = facility, StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(),
                    TimeStart = Time(from), TimeEnd = Time(to), PassingCount = 2, SampleCount = 1, StatsProfileUserId = rider
                };
                storage.Add(session);
            }
            else storage.Attach(session).Entity.TimeEnd = Time(to);
            storage.AddRange(Enumerable.Range(Math.Max(1, from), to - Math.Max(1, from) + 1).Select(i => new Sample
            {
                Id = Guid.NewGuid(), StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(), SessionId = session.Id, TransponderId = session.TransponderId,
                CoursePointStartId = points[(i - 1) % 2], CoursePointEndId = points[i % 2], TimeStart = Time(i - 1), TimeEnd = Time(i),
                Duration = Time(i) - Time(i - 1), Distance = 125, Speed = 15.6, ClosedLoopDistanceMetres = 250
            }));
        }
        await storage.SaveChangesAsync();
        return sessions;
    }
}

extern alias ChallengesApi;

using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>The Challenges service's score read on PostgreSQL, where the rollups it counts from are kept.</summary>
public sealed class ChallengeScoresTests
{
    private const string Route = "/api/statistics/challenge-scores";
    private static readonly Guid Facility = PublicStatisticsTestHost.Facility;
    private static readonly Guid Other = PublicStatisticsTestHost.OtherFacility;
    // Local midnights in Oslo, a day apart in winter: 23:00Z.
    private static readonly DateTime From = new(2026, 12, 23, 23, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = From.AddDays(7);

    [PublicStatisticsPostgreSqlFact]
    public async Task Laps_and_distance_equal_the_public_lap_totals_and_add_up_over_facilities()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var lap = Lap();
        var (ann, bo) = (Profile("Ann"), Profile("Bo"));
        await host.SeedAsync(
            Entry(lap, ann, 20, From.AddTicks(-10)), Entry(lap, ann, 20, From), Entry(lap, ann, 20, From.AddHours(30).AddMinutes(12)),
            Entry(lap, bo, 21, To.AddTicks(-10)), Entry(lap, bo, 21, To),
            Entry(lap, ann, 25, From.AddHours(5), Other, distance: 400), Entry(lap, bo, 25, From.AddHours(6), Other, distance: 400));
        using var service = Service(host);

        // Off the hour at both ends, so partial hours are read too.
        var (from, to) = (From.AddMinutes(-30), To.AddMinutes(30));
        var here = await Scores(service, Request(ChallengeScoreMetric.Laps) with { From = from, To = to });
        var board = (await PublicStatisticsDiscoveryTests.Anonymous(host).GetFromJsonAsync<PublicLapTotalsDTO>(
            $"/api/statistics/public/facilities/{Facility}/lap-totals?from={Iso(from)}&to={Iso(to)}"))!;
        Assert.Equal(board.Rows.Select(row => ((double)row.LapCount, row.TotalDistanceMetres)).Order(),
            here.Riders.Select(row => (row.Score, row.DistanceMetres!.Value)).Order());

        var single = await Scores(service, Request(ChallengeScoreMetric.Distance));
        var elsewhere = await Scores(service, Request(ChallengeScoreMetric.Distance) with { FacilityIds = [Other] });
        var both = await Scores(service, Request(ChallengeScoreMetric.Distance) with { FacilityIds = [Facility, Other] });
        Assert.Equal(500, Score(single, ann));
        Assert.Equal(250, Score(single, bo));
        Assert.Equal(900, Score(both, ann));
        Assert.Equal(650, Score(both, bo));
        Assert.All(both.Riders, rider => Assert.Equal(rider.Score,
            single.Riders.Single(r => r.RiderId == rider.RiderId).Score + elsewhere.Riders.Single(r => r.RiderId == rider.RiderId).Score));
        Assert.Equal("Lap", both.ItemName);
        Assert.False(both.RecomputePending);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task Private_riders_are_scored_only_when_named_and_marked()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var lap = Lap();
        var sprint = Sprint();
        var (open, hidden) = (Profile("Open"), Profile("Hidden", isPublic: false));
        await host.SeedAsync(Entry(lap, open, 20, From), Entry(lap, hidden, 19, From), Entry(sprint, open, 12, From.AddDays(1)),
            Entry(sprint, hidden, 11, From.AddDays(1)));
        using var service = Service(host);

        foreach (var request in new[] { Request(ChallengeScoreMetric.Laps), Request(ChallengeScoreMetric.ActiveDays), Best(sprint) })
        {
            var everyone = await Scores(service, request);
            Assert.Equal([(open.UserId, true)], everyone.Riders.Select(rider => (rider.RiderId, rider.IsPublic)));
            var named = await Scores(service, request with { RiderIds = [hidden.UserId] });
            Assert.Equal([(hidden.UserId, false)], named.Riders.Select(rider => (rider.RiderId, rider.IsPublic)));
        }
        Assert.Empty((await Scores(service, Request(ChallengeScoreMetric.Laps) with { RiderIds = [] })).Riders);

        var names = await (await service.PostAsJsonAsync(Route + "/rider-names", new ChallengeRiderNamesRequest([open.UserId, hidden.UserId, Guid.NewGuid()])))
            .Content.ReadFromJsonAsync<List<ChallengeRiderNameDTO>>();
        Assert.Equal([new(hidden.UserId, "Hidden", false), new(open.UserId, "Open", true)], names!.OrderBy(name => name.Name));
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task Active_days_are_local_days_across_daylight_saving_and_part_hour_zones()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var lap = Lap();
        var rider = Profile("Rider");
        // Oslo leaves summer time on 25 October 2026: its days start at 22:00Z before and 23:00Z after.
        DateTime Utc(int day, int hour, int minute = 0) => new(2026, 10, day, hour, minute, 0, DateTimeKind.Utc);
        await host.SeedAsync(
            Entry(lap, rider, 20, Utc(24, 21, 59)), Entry(lap, rider, 20, Utc(24, 22, 1)), // 24th and 25th
            Entry(lap, rider, 20, Utc(25, 22, 59)), Entry(lap, rider, 20, Utc(25, 23, 1)), // 25th and 26th
            Entry(lap, rider, 20, Utc(27, 18, 10)), Entry(lap, rider, 20, Utc(27, 18, 40))); // 27th; two days in India
        using var service = Service(host);
        var request = Request(ChallengeScoreMetric.ActiveDays) with { From = new(Utc(20, 0)), To = new(Utc(31, 0)) };

        Assert.Equal(4, Score(await Scores(service, request), rider));
        // Half past an hour, so both edges read entries of days the rollup has too.
        Assert.Equal(4, Score(await Scores(service, request with { From = new(Utc(24, 21, 30)), To = new(Utc(27, 18, 30)) }), rider));
        // India: 25th (twice), 26th (twice: 04:29 and 04:31), 27th 23:40 and 28th 00:10.
        Assert.Equal(4, Score(await Scores(service, request with { TimeZone = "Asia/Kolkata" }), rider));
        var utc = await Scores(service, request with { TimeZone = "UTC" });
        Assert.Equal(3, Score(utc, rider));
        Assert.Equal(6, Assert.Single(utc.Riders).Laps);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task Best_time_is_the_leaderboards_and_leaves_out_derny_paced_times_on_request()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var sprint = Sprint();
        var (ann, bo) = (Profile("Ann"), Profile("Bo"));
        var paced = Entry(sprint, ann, 9, From.AddHours(1));
        paced.DernyPaced = true;
        var invalid = Entry(sprint, bo, 5, From.AddHours(1));
        invalid.IsValid = false;
        invalid.InvalidReason = StatisticsEntryInvalidReason.BelowMinimumDuration;
        await host.SeedAsync(paced, invalid, Entry(sprint, ann, 12, From.AddHours(2)), Entry(sprint, bo, 13, From.AddHours(3)),
            Entry(sprint, bo, 11, From.AddHours(4), Other), Entry(sprint, bo, 8, To), Entry(sprint, ann, 8, From.AddTicks(-10)));
        using var service = Service(host);

        var unpaced = await Scores(service, Best(sprint) with { ExcludeDernyPaced = true });
        Assert.Equal((12d, 13d), (Score(unpaced, ann), Score(unpaced, bo)));
        Assert.Equal(From.AddHours(2), unpaced.Riders.Single(r => r.RiderId == ann.UserId).ResultAt!.Value.UtcDateTime);
        Assert.Equal("200m", unpaced.ItemName);
        Assert.Equal(9, Score(await Scores(service, Best(sprint)), ann));
        Assert.Equal(11, Score(await Scores(service, Best(sprint) with { FacilityIds = [Facility, Other] }), bo));

        // A period's bests walk the ordered index (RankingFilter.ProbeAsync): PostgreSQL would sort riders' histories instead.
        var commands = host.Sql.Commands.Select(command => command.Text).ToList();
        var probes = commands.Where(text => text.Contains("statistics_entry_total", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, probes.Count);
        Assert.All(probes, probe => Assert.StartsWith("SET LOCAL enable_sort = off;", commands[commands.IndexOf(probe) - 1]));
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task Periods_left_off_leaderboards_never_give_a_best_time_but_their_laps_count()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var (lap, sprint) = (Lap(), Sprint());
        var (ann, bo) = (Profile("Ann"), Profile("Bo"));
        var raced = Entry(sprint, ann, 9, From.AddHours(1));
        var racedOnly = Entry(sprint, bo, 8, From.AddHours(1));
        var racedLap = Entry(lap, ann, 20, From.AddHours(1));
        raced.LeaderboardExclusion = racedOnly.LeaderboardExclusion = racedLap.LeaderboardExclusion = LeaderboardExclusionKind.Race;
        await host.SeedAsync(raced, racedOnly, racedLap, Entry(sprint, ann, 12, From.AddHours(2)));
        using var service = Service(host);

        foreach (var excludeDernyPaced in new[] { false, true })
        {
            var best = Assert.Single((await Scores(service, Best(sprint) with { ExcludeDernyPaced = excludeDernyPaced })).Riders);
            Assert.Equal((ann.UserId, 12d), (best.RiderId, best.Score));
        }
        Assert.Equal(1, Score(await Scores(service, Request(ChallengeScoreMetric.Laps)), ann));
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task Results_before_the_official_opening_never_count_and_unknown_openings_stop_the_read()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var lap = Lap();
        var sprint = Sprint();
        var rider = Profile("Rider");
        await host.SeedAsync(Entry(lap, rider, 20, From.AddHours(1)), Entry(lap, rider, 20, From.AddDays(2)),
            Entry(sprint, rider, 9, From.AddHours(1)), Entry(sprint, rider, 12, From.AddDays(2)));
        host.Visibility.OfficialFrom[Facility] = new DateTimeOffset(From.AddDays(1));
        using var service = Service(host);

        Assert.Equal(1, Score(await Scores(service, Request(ChallengeScoreMetric.Laps)), rider));
        Assert.Equal(1, Score(await Scores(service, Request(ChallengeScoreMetric.ActiveDays)), rider));
        Assert.Equal(12, Score(await Scores(service, Best(sprint)), rider));

        host.Visibility.Failure = new HttpRequestException("Facilities is down.");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await service.PostAsJsonAsync(Route, Request(ChallengeScoreMetric.Laps))).StatusCode);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task A_queued_recompute_that_can_reach_the_period_is_reported()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        using var service = Service(host);
        async Task<bool> Pending(RecomputeRequest queued)
        {
            await host.SeedAsync(queued);
            var pending = (await Scores(service, Request(ChallengeScoreMetric.Laps))).RecomputePending;
            await host.MutateAsync(storage => { storage.Remove(queued); return Task.CompletedTask; });
            return pending;
        }
        RecomputeRequest Queue(DateTime? from, DateTime? to, Guid? facility = null, Guid? transponder = null) => new()
        {
            FromUtc = from, ToUtc = to, FacilityId = facility, TransponderId = transponder, Reason = RecomputeReason.Configuration,
            CreatedAtUtc = From
        };

        Assert.True(await Pending(Queue(null, null)));
        Assert.True(await Pending(Queue(From.AddDays(1), From.AddDays(1), Facility)));
        Assert.True(await Pending(Queue(To.AddHours(2), null, transponder: Guid.NewGuid())));
        Assert.False(await Pending(Queue(null, null, Other)));
        Assert.False(await Pending(Queue(To.AddDays(3), null, transponder: Guid.NewGuid())));
        Assert.False(await Pending(Queue(null, From.AddDays(-3))));
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task Only_the_challenges_service_account_reads_scores_and_bad_requests_are_explained()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        using var rider = PublicStatisticsDiscoveryTests.SignedIn(host);
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(host);
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Test-Role", "velotime-admin");
        using var export = Service(host, "export-api");
        using var service = Service(host);
        foreach (var (route, body) in new (string, object)[] { (Route, Request(ChallengeScoreMetric.Laps)), (Route + "/rider-names", new ChallengeRiderNamesRequest([])) })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(route, body)).StatusCode);
            foreach (var client in new[] { rider, admin, export })
                Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(route, body)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await service.PostAsJsonAsync(route, body)).StatusCode);
        }
        foreach (var bad in new[]
        {
            Request(ChallengeScoreMetric.BestTime), Request(ChallengeScoreMetric.Laps) with { StatisticsItemId = Guid.NewGuid() },
            Request((ChallengeScoreMetric)9), Request(ChallengeScoreMetric.Laps) with { FacilityIds = [] },
            Request(ChallengeScoreMetric.Laps) with { To = From }, Request(ChallengeScoreMetric.Laps) with { TimeZone = "Nowhere/Land" }
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await service.PostAsJsonAsync(Route, bad)).StatusCode);
    }

    private static ChallengeScoresRequest Request(ChallengeScoreMetric metric) =>
        new(metric, null, [Facility], new DateTimeOffset(From), new DateTimeOffset(To), "Europe/Oslo");

    private static ChallengeScoresRequest Best(SimpleStatisticsItemConfig config) =>
        Request(ChallengeScoreMetric.BestTime) with { StatisticsItemId = config.StatisticsItemId };

    private static double Score(ChallengeScoresDTO scores, StatsProfile rider) => scores.Riders.Single(row => row.RiderId == rider.UserId).Score;

    private static async Task<ChallengeScoresDTO> Scores(HttpClient client, ChallengeScoresRequest request)
    {
        using var response = await client.PostAsJsonAsync(Route, request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ChallengeScoresDTO>())!;
    }

    /// <summary>The Challenges service's own reader against the real routes, with nothing but its service role.</summary>
    [PublicStatisticsPostgreSqlFact]
    public async Task The_challenges_service_can_make_every_read_it_needs()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var sprint = Sprint();
        var ann = Profile("Ann");
        await host.SeedAsync(Entry(sprint, ann, 12, From.AddHours(2)));
        using var service = Service(host);
        var source = new ChallengesApi::VeloTime.Module.Challenges.Api.StatisticsChallengeScoreSource(new Client.StatisticsClient(service));

        Assert.Equal("200m", await source.ItemNameAsync(sprint.StatisticsItem.Id, default));
        Assert.Null(await source.ItemNameAsync(Guid.NewGuid(), default));
        Assert.Equal(new("Ann", true), (await source.NamesAsync([ann.UserId], default))[ann.UserId]);
        var reading = await source.ReadAsync(new(ChallengeMetric.BestTime, sprint.StatisticsItem.Id, [Facility], From, To, "Europe/Oslo", null), default);
        Assert.Equal((ann.UserId, 12d), reading.Riders.Select(r => (r.UserId, r.Score)).Single());

        foreach (var role in new[] { "export-api", "velotime-user" })
        {
            using var other = Service(host, role);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"{Route}/items/{sprint.StatisticsItem.Id}")).StatusCode);
        }
    }

    private static HttpClient Service(PublicStatisticsTestHost host, string role = "challenges-api")
    {
        var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
        client.DefaultRequestHeaders.Add("X-Test-Username", "service-account-velotime.challenges.api");
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private static StatsProfile Profile(string name, bool isPublic = true) =>
        new() { UserId = Guid.NewGuid(), ProfileName = name, IsPublic = isPublic };

    private static SimpleStatisticsItemConfig Lap() => Config(
        new StatisticsItem { Id = Guid.NewGuid(), Name = "Lap", DistanceMode = StatisticsDistanceMode.CourseLayout },
        PublicStatisticsTestHost.LapLine, PublicStatisticsTestHost.LapLine);

    private static SimpleStatisticsItemConfig Sprint() => Config(new StatisticsItem { Id = Guid.NewGuid(), Name = "200m", Distance = 200 },
        PublicStatisticsTestHost.Start, PublicStatisticsTestHost.End);

    private static SimpleStatisticsItemConfig Config(StatisticsItem item, Guid start, Guid end) => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = item, StatisticsItemId = item.Id, CoursePointStart = start, CoursePointEnd = end
    };

    private static StatisticsEntry Entry(SimpleStatisticsItemConfig config, StatsProfile rider, int seconds, DateTime timeEnd,
        Guid? facility = null, double? distance = null)
    {
        var metres = distance ?? (config.StatisticsItem.Name == "Lap" ? 250 : 200);
        return new()
        {
            Id = Guid.NewGuid(), StatisticsItem = config.StatisticsItem, StatisticsItemConfig = config, StatsProfile = rider,
            TransponderId = Guid.NewGuid(), Duration = TimeSpan.FromSeconds(seconds), Speed = metres / seconds, DistanceMetres = metres,
            Facility = new() { Id = facility ?? Facility }, TimeStart = timeEnd.AddSeconds(-seconds), TimeEnd = timeEnd
        };
    }
}

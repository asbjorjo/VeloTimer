using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// A facility's opening date (Facilities' official start): times ridden before it stay out of every public and
/// official read, for anonymous callers and platform admins alike, while other facilities are untouched. The sweep
/// calls every anonymous Statistics route and the signed-in results page; <see cref="EveryAnonymousRouteIsSwept"/> fails when a new one is added
/// without joining it.
/// </summary>
public sealed class FacilityOpeningDateTests
{
    private static readonly Guid Facility = PublicStatisticsTestHost.Facility;
    private static readonly Guid Other = PublicStatisticsTestHost.OtherFacility;
    private static readonly DateTime Opening = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Before = Opening.AddHours(-5);
    private static readonly DateTime After = Opening.AddHours(5);

    /// <summary>The anonymous routes the sweep covers (route patterns as mapped).</summary>
    private static readonly string[] Swept =
    [
        "/api/statistics/activity", "/api/statistics/best-results", "/api/statistics/hall-of-fame",
        "/api/statistics/hall-of-fame/categories", "/api/statistics/public/discovery",
        "/api/statistics/public/facilities/{facilityId}/latest", "/api/statistics/public/facilities/{facilityId}/leaderboard",
        "/api/statistics/public/facilities/{facilityId}/lap-totals", "/api/statistics/public/lap-totals",
        "/api/statistics/public/facilities/{facilityId:guid}/busy-hours",
    ];

    /// <summary>Anonymous reads with no times ridden in them: air density is the same before and after opening.</summary>
    private static readonly string[] NoRiddenTimes = ["/api/statistics/public/facilities/{facilityId:guid}/conditions-profile"];

    /// <summary>Anonymous streams: their own tests cover the opening date (FacilityLiveEndpointTests).</summary>
    private static readonly string[] Streams = ["/api/statistics/public/facilities/{facilityId:guid}/live"];

    [Fact]
    public async Task PublicReadsLeaveOutTimesBeforeOpening() => await AssertSweep(postgres: false, admin: false);

    [Fact]
    public async Task PublicReadsLeaveOutTimesBeforeOpeningForPlatformAdmins() => await AssertSweep(postgres: false, admin: true);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_PublicReadsLeaveOutTimesBeforeOpening() => await AssertSweep(postgres: true, admin: false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_PublicReadsLeaveOutTimesBeforeOpeningForPlatformAdmins() => await AssertSweep(postgres: true, admin: true);

    [Fact]
    public async Task EveryAnonymousRouteIsSwept()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        var anonymous = host.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null)
            .Where(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .Select(endpoint => "/" + endpoint.RoutePattern.RawText!.TrimStart('/'))
            .Where(route => route.StartsWith("/api/statistics/", StringComparison.Ordinal) && !route.Contains("/openapi/", StringComparison.Ordinal))
            .Distinct().Order().ToArray();
        // A new anonymous read must leave out times before a facility's opening and join the sweep below.
        Assert.Equal(Swept.Concat(NoRiddenTimes).Concat(Streams).Order().ToArray(), anonymous);
    }

    private static async Task AssertSweep(bool postgres, bool admin)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var lap = LapConfig();
        var sprint = SprintConfig();
        var (early, official, elsewhere) = (Profile("Early bird"), Profile("Official rider"), Profile("Elsewhere"));
        // Early bird rides only before opening, and faster than anyone; Official rider rides before and after; Elsewhere
        // rides the same hours at a facility without an opening date.
        await host.SeedAsync(
            Entry(lap, early, 15, Before), Entry(lap, early, 15, Before.AddMinutes(1)),
            Entry(sprint, early, 9, Before),
            Entry(lap, official, 16, Before), Entry(lap, official, 20, After), Entry(lap, official, 21, After.AddMinutes(1)),
            Entry(sprint, official, 12, After),
            Entry(lap, elsewhere, 18, Before, Other),
            Session(early, Before.AddHours(-1), Before), Session(official, After.AddHours(-1), After),
            Session(official, Before.AddHours(-1), Before.AddMinutes(1)));
        host.Visibility.OfficialFrom[Facility] = new DateTimeOffset(Opening);
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        if (admin)
        {
            // A platform admin (owner decision 2026-12-11: official views are the same for everyone).
            client.DefaultRequestHeaders.Remove("X-Test-Anonymous");
            client.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
            client.DefaultRequestHeaders.Add("X-Test-Role", "velotime.admin");
        }

        var from = Format(Opening.AddDays(-2));
        var to = Format(Opening.AddDays(2));
        var bodies = new List<string>();
        async Task<T> Get<T>(string url)
        {
            using var response = await client.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {body}");
            bodies.Add(body);
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }

        var facility = $"public/facilities/{Facility:D}";
        var latest = await Get<PublicLatestEntriesDTO>($"/api/statistics/{facility}/latest?itemId={lap.StatisticsItem.Id:D}");
        Assert.Equal(["Official rider", "Official rider"], latest.Entries.Select(entry => entry.ProfileName));
        foreach (var window in new[] { "", $"&from={from}", $"&from={from}&to={to}" })
        {
            var board = await Get<PublicLeaderboardDTO>($"/api/statistics/{facility}/leaderboard?itemId={lap.StatisticsItem.Id:D}{window}");
            Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single(board.Rows).Duration);
        }
        foreach (var window in new[] { "", $"from={from}", $"from={from}&to={to}" })
        {
            var totals = await Get<PublicLapTotalsDTO>($"/api/statistics/{facility}/lap-totals?{window}");
            Assert.Equal(2, Assert.Single(totals.Rows).LapCount);
            var all = await Get<PublicLapTotalsDTO>($"/api/statistics/public/lap-totals?{window}");
            Assert.Equal([("Official rider", 2L), ("Elsewhere", 1L)], all.Rows.Select(row => (row.ProfileName, row.LapCount)));
        }

        foreach (var scope in new[] { "", $"&facilityId={Facility:D}" })
        {
            var times = await Get<HallOfFameDTO>($"/api/statistics/hall-of-fame?category=lap{scope}");
            Assert.Equal(scope == "" ? ["Elsewhere", "Official rider"] : ["Official rider"], times.Times.Select(row => row.ProfileName));
            var laps = await Get<HallOfFameDTO>($"/api/statistics/hall-of-fame?category=laps{scope}");
            Assert.Equal(scope == "" ? [("Official rider", 2L), ("Elsewhere", 1L)] : [("Official rider", 2L)],
                laps.Laps.Select(row => (row.ProfileName, row.LapCount)));
            var sprints = await Get<HallOfFameDTO>($"/api/statistics/hall-of-fame?category=200m{scope}");
            Assert.Equal(TimeSpan.FromSeconds(12), Assert.Single(sprints.Times).Duration);
            var best = await Get<IReadOnlyList<BestStatisticsResultDTO>>($"/api/statistics/best-results?from={from}&to={to}{scope}");
            Assert.DoesNotContain(best, result => result.ProfileName == "Early bird");
            Assert.Contains(best, result => result.ProfileName == "Official rider" && result.Duration == TimeSpan.FromSeconds(12));
            var activity = await Get<ActivitySummaryDTO>($"/api/statistics/activity?from={from}&to={to}{scope}");
            Assert.Equal((1, 1), (activity.Sessions, activity.Riders));
        }
        // Busy hours' periods end at today's local midnight, long after this opening; PublicFacilityPatternsEndpointTests
        // covers a period that starts at the opening.
        await Get<PublicBusyHoursDTO>($"/api/statistics/{facility}/busy-hours");
        await Get<HallOfFameCategoriesDTO>("/api/statistics/hall-of-fame/categories");
        await Get<PublicStatisticsDiscoveryDTO>("/api/statistics/public/discovery");
        // Results pages compare (time, id) tuples, which only PostgreSQL translates.
        if (postgres)
        {
        // They need a sign-in.
        client.DefaultRequestHeaders.Remove("X-Test-Anonymous");
        var results = await Get<PublicStatisticsResultsPageDTO>(
            $"/api/statistics/public/results?{PublicStatisticsDiscoveryTests.SelectionQuery(sprint.StatisticsItem.Id, sprint.Id)}");
        Assert.Equal(["Official rider"], results.Items.Select(item => item.ProfileName));
        if (!admin) client.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        }

        Assert.All(bodies, body => Assert.DoesNotContain("Early bird", body));

        // Without an opening date every time counts again: the cached boards key on the official starts.
        host.Visibility.OfficialFrom.Clear();
        var open = await Get<PublicLeaderboardDTO>($"/api/statistics/{facility}/leaderboard?itemId={lap.StatisticsItem.Id:D}");
        Assert.Equal(["Early bird", "Official rider"], open.Rows.Select(row => row.ProfileName));
        var openLaps = await Get<HallOfFameDTO>("/api/statistics/hall-of-fame?category=laps");
        Assert.Equal([("Official rider", 3L), ("Early bird", 2L), ("Elsewhere", 1L)], openLaps.Laps.Select(row => (row.ProfileName, row.LapCount)));
    }

    private static string Format(DateTime utc) => Uri.EscapeDataString(new DateTimeOffset(utc).ToString("O"));

    private static StatsProfile Profile(string name) => new() { UserId = Guid.NewGuid(), ProfileName = name, IsPublic = true };

    private static SimpleStatisticsItemConfig LapConfig() => new()
    {
        Id = Guid.NewGuid(),
        StatisticsItem = new() { Id = Guid.NewGuid(), Name = "Lap", Distance = 0, DistanceMode = StatisticsDistanceMode.CourseLayout },
        CoursePointStart = PublicStatisticsTestHost.LapLine, CoursePointEnd = PublicStatisticsTestHost.LapLine
    };

    private static SimpleStatisticsItemConfig SprintConfig() => new()
    {
        Id = Guid.NewGuid(),
        StatisticsItem = new() { Id = Guid.NewGuid(), Name = "200m", Distance = 200, HallOfFameCategory = "200m" },
        CoursePointStart = PublicStatisticsTestHost.Start, CoursePointEnd = PublicStatisticsTestHost.End
    };

    private static StatisticsEntry Entry(SimpleStatisticsItemConfig config, StatsProfile profile, int seconds, DateTime timeEnd,
        Guid? facility = null)
    {
        var distance = config.StatisticsItem.DistanceMode == StatisticsDistanceMode.CourseLayout ? 250d : config.StatisticsItem.Distance;
        return new()
        {
            Id = Guid.NewGuid(), StatisticsItem = config.StatisticsItem, StatisticsItemConfig = config, StatsProfile = profile,
            TransponderId = Guid.NewGuid(), Duration = TimeSpan.FromSeconds(seconds), Speed = distance / seconds,
            DistanceMetres = config.StatisticsItem.DistanceMode == StatisticsDistanceMode.CourseLayout ? 250 : null,
            Facility = new() { Id = facility ?? Facility }, TimeStart = timeEnd.AddSeconds(-seconds), TimeEnd = timeEnd
        };
    }

    private static RidingSession Session(StatsProfile profile, DateTime start, DateTime end) => new()
    {
        Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = Facility,
        StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(),
        TimeStart = start, TimeEnd = end, DistanceMetres = 1000, PassingCount = 5, StatsProfileUserId = profile.UserId
    };
}

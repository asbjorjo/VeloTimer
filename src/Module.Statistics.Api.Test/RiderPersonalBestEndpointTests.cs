using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

public sealed class RiderPersonalBestEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private const string Me = "/api/statistics/me";
    private static readonly DateTime Now = new(2026, 11, 28, 18, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Home = Guid.Parse("10000000-0000-0000-0000-000000000011");
    private static readonly Guid Away = Guid.Parse("10000000-0000-0000-0000-000000000012");
    private static readonly Guid Rider = Guid.Parse("5b8a3f0e-1c2d-4e5f-8a9b-0c1d2e3f4a5b");
    private static readonly Guid Other = Guid.Parse("6c9b4f1f-2d3e-4f60-9bac-1d2e3f4a5b6c");

    // The lap: a layout-distance item looping on the lap line (its laps record 250 m snapshots).
    private readonly StatisticsItem lap = new()
    {
        Id = Guid.NewGuid(), Name = "Lap", Distance = 0, DistanceMode = StatisticsDistanceMode.CourseLayout
    };
    private readonly StatisticsItem flying = new() { Id = Guid.NewGuid(), Name = "200m", Distance = 200 };
    private readonly StatisticsItem kilo = new() { Id = Guid.NewGuid(), Name = "1000m", Distance = 1000 };
    private readonly StatisticsItem layoutLap = new()
    {
        Id = Guid.NewGuid(), Name = "Course lap", Distance = 0, DistanceMode = StatisticsDistanceMode.CourseLayout
    };
    private readonly StatisticsFacility home = new() { Id = Home };
    private readonly StatisticsFacility away = new() { Id = Away };
    private readonly Guid homeSession = Guid.NewGuid();
    private readonly Guid awaySession = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        factory.Visibility.Reset();
        await factory.InitializeDatabaseAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task PersonalBests_ListTheBestValidResultPerItemWithWhenAndWhereAndTheLapCount()
    {
        var entries = await SeedAsync();
        using var client = RiderClient();

        var bests = (await client.GetFromJsonAsync<RiderPersonalBestsDTO>($"{Me}/personal-bests"))!;
        // Course-layout items first (they rank by speed), then by distance.
        Assert.Equal(["Course lap", "Lap", "200m", "1000m"], bests.Bests.Select(b => b.Name));
        var fly = bests.Bests.Single(b => b.StatisticsItemId == flying.Id);
        Assert.Equal(TimeSpan.FromSeconds(11), fly.Best.Duration); // away beats home; the 10 s effort is invalid
        Assert.Equal(Away, fly.Best.FacilityId);
        Assert.Equal(awaySession, fly.Best.SessionId);
        Assert.Equal(entries["fly-away"].TimeEnd, fly.Best.TimeEnd.UtcDateTime);
        Assert.Equal(3, fly.ValidCount);
        Assert.False(fly.RankBySpeed);
        var course = bests.Bests.Single(b => b.StatisticsItemId == layoutLap.Id);
        Assert.True(course.RankBySpeed);
        Assert.Equal(Away, course.Best.FacilityId); // slower time on a longer lap is the faster ride
        // Five valid laps of 250 m; the other rider's 15 s lap and the invalid one do not count.
        Assert.Equal(5, bests.LapCount);
        Assert.Equal(1250, bests.LapDistanceMetres);
    }

    [Fact]
    public async Task TopResults_AreBestFirstAcrossFacilitiesAndSkipOverlappingWindows()
    {
        await SeedAsync();
        using var client = RiderClient();

        var flyTop = (await client.GetFromJsonAsync<RiderItemTopResultsDTO>($"{Me}/items/{flying.Id}/personal-bests"))!;
        Assert.Equal([11d, 12d, 13d], flyTop.Results.Select(r => r.Duration.TotalSeconds));
        Assert.Equal([Away, Home, Home], flyTop.Results.Select(r => r.FacilityId));
        Assert.Equal([11d], (await client.GetFromJsonAsync<RiderItemTopResultsDTO>($"{Me}/items/{flying.Id}/personal-bests?limit=1"))!
            .Results.Select(r => r.Duration.TotalSeconds));

        // Sliding 1000 m windows over one effort count once; a later separate effort counts.
        var kiloTop = (await client.GetFromJsonAsync<RiderItemTopResultsDTO>($"{Me}/items/{kilo.Id}/personal-bests"))!;
        Assert.Equal([70d, 75d], kiloTop.Results.Select(r => r.Duration.TotalSeconds));

        var courseTop = (await client.GetFromJsonAsync<RiderItemTopResultsDTO>($"{Me}/items/{layoutLap.Id}/personal-bests"))!;
        Assert.True(courseTop.RankBySpeed);
        Assert.Equal([Away, Home], courseTop.Results.Select(r => r.FacilityId));

        Assert.Empty((await client.GetFromJsonAsync<RiderItemTopResultsDTO>($"{Me}/items/{lap.Id}/personal-bests?limit=50"))!
            .Results.Where(r => r.Duration == TimeSpan.FromSeconds(15)));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Me}/items/{Guid.NewGuid()}/personal-bests")).StatusCode);
        foreach (var query in new[] { "limit=0", "limit=51" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Me}/items/{flying.Id}/personal-bests?{query}")).StatusCode);
    }

    [Fact]
    public async Task HiddenFacilities_AreLeftOut()
    {
        await SeedAsync();
        factory.Visibility.Hide(Away);
        using var client = RiderClient();

        var bests = (await client.GetFromJsonAsync<RiderPersonalBestsDTO>($"{Me}/personal-bests"))!;
        Assert.All(bests.Bests, best => Assert.Equal(Home, best.Best.FacilityId));
        Assert.Equal(TimeSpan.FromSeconds(12), bests.Bests.Single(b => b.StatisticsItemId == flying.Id).Best.Duration);
        Assert.Equal(4, bests.LapCount);
        Assert.All((await client.GetFromJsonAsync<RiderItemTopResultsDTO>($"{Me}/items/{flying.Id}/personal-bests"))!.Results,
            result => Assert.Equal(Home, result.FacilityId));
    }

    [Fact]
    public async Task EmptyRider_HasNoBestsAndNoLaps()
    {
        await SeedAsync();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());

        var bests = (await client.GetFromJsonAsync<RiderPersonalBestsDTO>($"{Me}/personal-bests"))!;
        Assert.Empty(bests.Bests);
        Assert.Equal(0, bests.LapCount);
    }

    [Fact]
    public async Task RiderRoutes_MatchMeForTheRiderAndTheirCoachAndForbidOthers()
    {
        await SeedAsync();
        using var own = RiderClient();
        using var coach = factory.CreateClient();
        coach.DefaultRequestHeaders.Add("X-Test-Subject", "8ebd6131-4f50-4182-9cde-3f4a5b6c7d8e");
        coach.DefaultRequestHeaders.Add("X-Test-Grant", $"rider.view|rider|{Rider:D}");
        var riderRoot = $"/api/statistics/riders/{Rider}";

        foreach (var client in new[] { own, coach })
        foreach (var (me, rider) in new[]
                 {
                     ($"{Me}/personal-bests", $"{riderRoot}/personal-bests"),
                     ($"{Me}/items/{flying.Id}/personal-bests", $"{riderRoot}/items/{flying.Id}/personal-bests"),
                 })
        {
            var expected = await own.GetAsync(me);
            var actual = await client.GetAsync(rider);
            Assert.Equal(HttpStatusCode.OK, actual.StatusCode);
            Assert.Equal("no-store", actual.Headers.CacheControl?.ToString());
            Assert.Equal(await expected.Content.ReadAsStringAsync(), await actual.Content.ReadAsStringAsync());
        }

        using var other = factory.CreateClient();
        other.DefaultRequestHeaders.Add("X-Test-Subject", Other.ToString());
        using var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Test-Subject", Other.ToString());
        admin.DefaultRequestHeaders.Add("X-Test-Role", "velotime-admin");
        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        foreach (var route in new[] { $"{riderRoot}/personal-bests", $"{riderRoot}/items/{flying.Id}/personal-bests" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Me}/personal-bests")).StatusCode);
    }

    private HttpClient RiderClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", Rider.ToString());
        return client;
    }

    private async Task<Dictionary<string, StatisticsEntry>> SeedAsync()
    {
        var rider = new StatsProfile { UserId = Rider, ProfileName = "Me", IsPublic = false };
        var other = new StatsProfile { UserId = Other, ProfileName = "Someone", IsPublic = true };
        var lapConfig = Config(lap);
        var flyConfig = Config(flying);
        var kiloConfig = Config(kilo);
        var courseConfig = Config(layoutLap);
        var t = Now.AddDays(-3);
        var entries = new Dictionary<string, StatisticsEntry>
        {
            ["fly-home-12"] = Entry(homeSession, home, flying, flyConfig, rider, t.AddMinutes(1), 12),
            ["fly-home-13"] = Entry(homeSession, home, flying, flyConfig, rider, t.AddMinutes(2), 13),
            ["fly-home-invalid"] = Entry(homeSession, home, flying, flyConfig, rider, t.AddMinutes(3), 10, valid: false),
            ["fly-away"] = Entry(awaySession, away, flying, flyConfig, rider, Now.AddDays(-1), 11),
            ["fly-other"] = Entry(homeSession, home, flying, flyConfig, other, t.AddMinutes(4), 9),
            // Two overlapping windows of one effort (70 s best), then a separate 75 s effort.
            ["kilo-a"] = Entry(homeSession, home, kilo, kiloConfig, rider, t.AddMinutes(10), 70),
            ["kilo-b"] = Entry(homeSession, home, kilo, kiloConfig, rider, t.AddMinutes(10).AddSeconds(18), 72),
            ["kilo-c"] = Entry(homeSession, home, kilo, kiloConfig, rider, t.AddMinutes(20), 75),
            // A 250 m lap at home (18 s, 13.9 m/s) and a 333 m lap away (22 s, 15.1 m/s).
            ["course-home"] = Entry(homeSession, home, layoutLap, courseConfig, rider, t.AddMinutes(30), 18, metres: 250),
            ["course-away"] = Entry(awaySession, away, layoutLap, courseConfig, rider, Now.AddDays(-1).AddMinutes(5), 22, metres: 333),
            ["other-lap"] = Entry(homeSession, home, lap, lapConfig, other, t.AddMinutes(41), 15),
            ["lap-invalid"] = Entry(homeSession, home, lap, lapConfig, rider, t.AddMinutes(45), 17, valid: false),
            ["lap-away"] = Entry(awaySession, away, lap, lapConfig, rider, Now.AddDays(-1).AddMinutes(9), 19),
        };
        for (var i = 0; i < 4; i++)
            entries[$"lap-{i}"] = Entry(homeSession, home, lap, lapConfig, rider, t.AddMinutes(40).AddSeconds(i * 20), 20 + i);

        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.AddRange(entries.Values);
        await storage.SaveChangesAsync();
        return entries;
    }

    /// <summary>The item named Lap gets the lap configuration (the layout's lap line to itself); others a random course.</summary>
    private static SimpleStatisticsItemConfig Config(StatisticsItem item)
    {
        var lap = item.Name == "Lap";
        return new()
        {
            Id = Guid.NewGuid(), StatisticsItem = item,
            CoursePointStart = lap ? TestFacilityCourses.LapLine : Guid.NewGuid(),
            CoursePointEnd = lap ? TestFacilityCourses.LapLine : Guid.NewGuid()
        };
    }

    private static double Metres(StatisticsItem item) => item.Distance > 0 ? item.Distance : 250;

    private static StatisticsEntry Entry(Guid session, StatisticsFacility facility, StatisticsItem item, StatisticsItemConfig config,
        StatsProfile profile, DateTime end, double seconds, bool valid = true, double? metres = null) => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = item, StatisticsItemConfig = config, StatsProfile = profile,
        TransponderId = Guid.NewGuid(), Facility = facility, SessionId = session,
        TimeStart = end.AddSeconds(-seconds), TimeEnd = end, Duration = TimeSpan.FromSeconds(seconds),
        Speed = (metres ?? Metres(item)) / seconds, DistanceMetres = metres ?? Metres(item), IsValid = valid,
        InvalidReason = valid ? null : StatisticsEntryInvalidReason.ManuallyInvalidated,
        ManualInvalidationChangedByUserId = valid ? null : Guid.NewGuid(),
        ManualInvalidationChangedAtUtc = valid ? null : new DateTimeOffset(end, TimeSpan.Zero)
    };
}

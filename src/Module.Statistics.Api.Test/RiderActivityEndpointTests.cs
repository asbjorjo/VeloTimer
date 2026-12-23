using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>The rider activity series behind the My riding overview (docs/rider-overview-plan.md).</summary>
public sealed class RiderActivityEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private const string Me = "/api/statistics/me/activity";
    private static readonly Guid Home = Guid.Parse("10000000-0000-0000-0000-000000000021");
    private static readonly Guid Away = Guid.Parse("10000000-0000-0000-0000-000000000022");
    private static readonly Guid Rider = Guid.Parse("5b8a3f0e-1c2d-4e5f-8a9b-0c1d2e3f4a5b");
    private static readonly Guid Other = Guid.Parse("6c9b4f1f-2d3e-4f60-9bac-1d2e3f4a5b6c");

    public async Task InitializeAsync()
    {
        factory.Visibility.Reset();
        await factory.InitializeDatabaseAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Weeks_StartOnMondayInTheTimeZoneAndCountListedSessionsOnly()
    {
        await SeedAsync(
            // Sunday 29 Nov 2026 23:30 in Oslo (22:30 UTC) is the week of 23 Nov; Monday 00:30 local is the next week.
            Session(Rider, Utc(2026, 11, 29, 22, 30), 1, 1000),
            Session(Rider, Utc(2026, 11, 29, 23, 30), 2, 2000),
            Session(Rider, Utc(2026, 12, 2, 17, 0), 1, 3000),
            Session(Rider, Utc(2026, 12, 3, 17, 0), 0, 9000),  // a warm-up without a valid result is not listed
            Session(Other, Utc(2026, 12, 3, 17, 0), 3, 9000)); // someone else's
        using var client = Client(Rider);

        var series = (await client.GetFromJsonAsync<RiderActivitySeriesDTO>(
            $"{Me}?from={Q(Utc(2026, 11, 25, 12, 0))}&to={Q(Utc(2026, 12, 9, 12, 0))}&bucket=week&timeZone=Europe/Oslo"))!;

        Assert.Equal("week", series.Bucket);
        Assert.Equal("Europe/Oslo", series.TimeZone);
        Assert.Equal([Utc(2026, 11, 22, 23, 0), Utc(2026, 11, 29, 23, 0), Utc(2026, 12, 6, 23, 0)],
            series.Buckets.Select(b => b.Start.UtcDateTime));
        Assert.Equal(Utc(2026, 12, 13, 23, 0), series.Buckets[^1].End.UtcDateTime);
        Assert.Equal([1, 2, 0], series.Buckets.Select(b => b.Sessions));
        Assert.Equal([1000d, 5000d, 0d], series.Buckets.Select(b => b.DistanceMetres));
        Assert.Equal(TimeSpan.FromMinutes(20), series.Buckets[1].MovingTime);
        Assert.Equal(TimeSpan.FromMinutes(80), series.Buckets[1].TimeOnTrack);
    }

    [Fact]
    public async Task Months_AndDays_FollowTheLocalCalendarAcrossDaylightSaving()
    {
        await SeedAsync(Session(Rider, Utc(2026, 3, 29, 9, 0), 1, 500), Session(Rider, Utc(2026, 4, 2, 9, 0), 1, 700));
        using var client = Client(Rider);

        var months = (await client.GetFromJsonAsync<RiderActivitySeriesDTO>(
            $"{Me}?from={Q(Utc(2026, 3, 10, 0, 0))}&to={Q(Utc(2026, 4, 10, 0, 0))}&bucket=month&timeZone=Europe/Oslo"))!;
        // March starts at +01:00, April at +02:00 (summer time began on 29 March).
        Assert.Equal([Utc(2026, 2, 28, 23, 0), Utc(2026, 3, 31, 22, 0)], months.Buckets.Select(b => b.Start.UtcDateTime));
        Assert.Equal([500d, 700d], months.Buckets.Select(b => b.DistanceMetres));

        var days = (await client.GetFromJsonAsync<RiderActivitySeriesDTO>(
            $"{Me}?from={Q(Utc(2026, 3, 28, 12, 0))}&to={Q(Utc(2026, 3, 30, 12, 0))}&bucket=day&timeZone=Europe/Oslo"))!;
        // The day of the change is 23 hours long.
        Assert.Equal(TimeSpan.FromHours(23), days.Buckets[1].End - days.Buckets[1].Start);
        Assert.Equal([0, 1, 0], days.Buckets.Select(b => b.Sessions));
    }

    [Fact]
    public async Task ASessionThatChangedHands_CountsTheOwnersPartOnly()
    {
        var lent = Session(Rider, Utc(2026, 12, 2, 17, 0), 2, 3000);
        lent.OwnedUntil = lent.TimeStart.AddMinutes(5);
        var othersOnly = Session(Rider, Utc(2026, 12, 3, 17, 0), 1, 4000);
        othersOnly.OwnedUntil = othersOnly.TimeStart.AddMinutes(5);
        await SeedAsync(lent, othersOnly);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var lap = new StatisticsItem { Id = Guid.NewGuid(), Name = "Lap", Distance = 250 };
            var config = new SimpleStatisticsItemConfig
            {
                Id = Guid.NewGuid(), StatisticsItem = lap, CoursePointStart = Guid.NewGuid(), CoursePointEnd = Guid.NewGuid()
            };
            foreach (var (session, owner, minute) in new[] { (lent, Rider, 1), (lent, Other, 30), (othersOnly, Other, 30) })
            {
                var start = session.TimeStart.AddMinutes(minute);
                storage.Add(new Sample
                {
                    Id = Guid.NewGuid(), StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(), SessionId = session.Id,
                    TransponderId = session.TransponderId, CoursePointStartId = Guid.NewGuid(), CoursePointEndId = Guid.NewGuid(),
                    TimeStart = start, TimeEnd = start.AddSeconds(20), Duration = TimeSpan.FromSeconds(20), Distance = 250, Speed = 12.5
                });
                storage.Add(new StatisticsEntry
                {
                    Id = Guid.NewGuid(), StatisticsItem = lap, StatisticsItemConfig = config, StatsProfileUserId = owner,
                    TransponderId = session.TransponderId, Facility = new() { Id = session.FacilityId }, SessionId = session.Id,
                    TimeStart = start, TimeEnd = start.AddSeconds(20), Duration = TimeSpan.FromSeconds(20), Speed = 12.5,
                    DistanceMetres = 250, IsValid = true
                });
            }
            await storage.SaveChangesAsync();
        }
        using var client = Client(Rider);

        var week = Assert.Single((await client.GetFromJsonAsync<RiderActivitySeriesDTO>(
            $"{Me}?from={Q(Utc(2026, 11, 30, 0, 0))}&to={Q(Utc(2026, 12, 7, 0, 0))}"))!.Buckets);
        Assert.Equal((1, 250d, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(80)),
            (week.Sessions, week.DistanceMetres, week.MovingTime, week.TimeOnTrack));
    }

    [Fact]
    public async Task HiddenFacilities_AreLeftOut()
    {
        await SeedAsync(Session(Rider, Utc(2026, 12, 2, 17, 0), 1, 3000), At(Session(Rider, Utc(2026, 12, 3, 17, 0), 1, 4000), Away));
        factory.Visibility.Hide(Away);
        using var client = Client(Rider);

        var series = (await client.GetFromJsonAsync<RiderActivitySeriesDTO>(
            $"{Me}?from={Q(Utc(2026, 11, 30, 0, 0))}&to={Q(Utc(2026, 12, 7, 0, 0))}"))!;
        Assert.Equal(3000d, Assert.Single(series.Buckets).DistanceMetres);
        Assert.Equal("UTC", series.TimeZone);
    }

    [Fact]
    public async Task RiderRoute_MatchesMeForTheRiderAndTheirCoachAndForbidsOthers()
    {
        await SeedAsync(Session(Rider, Utc(2026, 12, 2, 17, 0), 1, 3000));
        var query = $"?from={Q(Utc(2026, 11, 1, 0, 0))}&to={Q(Utc(2026, 12, 7, 0, 0))}&bucket=month&timeZone=Europe/Oslo";
        using var own = Client(Rider);
        using var coach = Client(Guid.Parse("8ebd6131-4f50-4182-9cde-3f4a5b6c7d8e"));
        coach.DefaultRequestHeaders.Add("X-Test-Grant", $"rider.view|rider|{Rider:D}");
        var expected = await (await own.GetAsync(Me + query)).Content.ReadAsStringAsync();

        foreach (var client in new[] { own, coach })
        {
            var response = await client.GetAsync($"/api/statistics/riders/{Rider}/activity{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            Assert.Equal(expected, await response.Content.ReadAsStringAsync());
        }

        using var other = Client(Other);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/statistics/riders/{Rider}/activity{query}")).StatusCode);
    }

    [Theory]
    [InlineData("bucket=year")]
    [InlineData("timeZone=Mars/Olympus")]
    [InlineData("bucket=day&span=101")]
    [InlineData("reversed=1")]
    public async Task InvalidQueries_AreRejected(string query)
    {
        using var client = Client(Rider);
        var from = Utc(2026, 1, 1, 0, 0);
        var to = query.Contains("span=101") ? from.AddDays(101) : from.AddDays(10);
        if (query.Contains("reversed")) (from, to) = (to, from);
        var response = await client.GetAsync($"{Me}?from={Q(from)}&to={Q(to)}&{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task OneHundredDays_IsTheLongestDailySeries()
    {
        using var client = Client(Rider);
        var from = Utc(2026, 1, 1, 0, 0);
        var series = (await client.GetFromJsonAsync<RiderActivitySeriesDTO>($"{Me}?from={Q(from)}&to={Q(from.AddDays(100))}&bucket=day"))!;
        Assert.Equal(RiderActivityBuckets.MaxBuckets, series.Buckets.Count);
    }

    private async Task SeedAsync(params RidingSession[] sessions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.AddRange(new StatsProfile { UserId = Rider, ProfileName = "Me" }, new StatsProfile { UserId = Other, ProfileName = "Other" });
        storage.AddRange(sessions);
        await storage.SaveChangesAsync();
    }

    private HttpClient Client(Guid subject)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", subject.ToString());
        return client;
    }

    private static DateTime Utc(int year, int month, int day, int hour, int minute) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static string Q(DateTime value) => Uri.EscapeDataString(new DateTimeOffset(value).ToString("O"));

    private static RidingSession At(RidingSession session, Guid facility)
    {
        session.FacilityId = facility;
        return session;
    }

    private static RidingSession Session(Guid owner, DateTime start, int validEntries, double metres) => new()
    {
        Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = Home, StartPassingId = Guid.NewGuid(),
        EndPassingId = Guid.NewGuid(), TimeStart = start, TimeEnd = start.AddMinutes(40), PassingCount = 10, SampleCount = 9,
        DistanceMetres = metres, MovingTime = TimeSpan.FromMinutes(10), MaxSpeed = 16.5, ValidEntryCount = validEntries,
        StatsProfileUserId = owner
    };
}

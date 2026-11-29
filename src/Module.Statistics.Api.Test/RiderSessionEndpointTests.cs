using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

public sealed class RiderSessionEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private const string Root = "/api/statistics/me/sessions";
    private static readonly DateTime Now = new(2026, 11, 28, 18, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Facility = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Rider = Guid.Parse("5b8a3f0e-1c2d-4e5f-8a9b-0c1d2e3f4a5b");
    private static readonly Guid Other = Guid.Parse("6c9b4f1f-2d3e-4f60-9bac-1d2e3f4a5b6c");

    private readonly StatisticsItem lap = new() { Id = Guid.NewGuid(), Name = "Lap", Distance = 250 };
    private readonly StatisticsItem flying = new() { Id = Guid.NewGuid(), Name = "Flying 200 m", Distance = 200 };
    private readonly RidingSession today = Session(Rider, Now.AddHours(-2), 3);
    private readonly RidingSession warmUp = Session(Rider, Now.AddHours(-1), 0);
    private readonly RidingSession lastWeek = Session(Rider, Now.AddDays(-7), 1);
    private readonly RidingSession someoneElse = Session(Other, Now.AddHours(-3), 2);
    private readonly List<StatisticsEntry> entries = [];

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task List_ShowsOnlyOwnSessionsWithAValidResultNewestFirstAndPages()
    {
        await SeedAsync();
        using var client = RiderClient();

        var page = (await client.GetFromJsonAsync<RiderSessionsPageDTO>(Root))!;
        Assert.Equal([today.Id, lastWeek.Id], page.Sessions.Select(s => s.Id));
        Assert.Null(page.NextOffset);
        var first = page.Sessions[0];
        Assert.Equal(["Flying 200 m", "Lap"], first.Items.Select(i => i.Name)); // shortest item first
        Assert.Equal(TimeSpan.FromMinutes(40), first.TimeOnTrack);
        Assert.Equal(1000d / 120, first.AverageSpeed!.Value, 9);
        Assert.Equal(16.5, first.MaxSpeed);

        var paged = (await client.GetFromJsonAsync<RiderSessionsPageDTO>($"{Root}?pageSize=1"))!;
        Assert.Equal(today.Id, Assert.Single(paged.Sessions).Id);
        Assert.Equal(1, paged.NextOffset);
        var since = Uri.EscapeDataString(Now.AddDays(-1).ToString("O"));
        Assert.Equal(today.Id, Assert.Single((await client.GetFromJsonAsync<RiderSessionsPageDTO>($"{Root}?from={since}"))!.Sessions).Id);
        Assert.Empty((await client.GetFromJsonAsync<RiderSessionsPageDTO>($"{Root}?facilityId={Guid.NewGuid()}"))!.Sessions);
    }

    [Fact]
    public async Task Detail_ReturnsBestValidResultPerItemAndHidesOtherRiders()
    {
        await SeedAsync();
        using var client = RiderClient();

        var detail = (await client.GetFromJsonAsync<RiderSessionDetailDTO>($"{Root}/{today.Id}"))!;
        Assert.Equal(today.Id, detail.Session.Id);
        Assert.Collection(detail.Bests,
            best =>
            {
                Assert.Equal(flying.Id, best.StatisticsItemId);
                Assert.Equal(TimeSpan.FromSeconds(12), best.BestDuration);
                Assert.Equal((1, 1), (best.ValidCount, best.TotalCount));
                Assert.True(best.IsPersonalBest);
                Assert.Null(best.PreviousSessionId);
                Assert.Null(best.PreviousBestDuration);
            },
            best =>
            {
                Assert.Equal(lap.Id, best.StatisticsItemId);
                Assert.Equal(TimeSpan.FromSeconds(20), best.BestDuration); // the faster 18 s lap is invalid
                Assert.Equal(250d / 20, best.BestSpeed);
                Assert.Equal((2, 3), (best.ValidCount, best.TotalCount)); // the other rider's lap is not counted
                Assert.True(best.IsPersonalBest); // the other rider's 15 s lap does not count
                Assert.Equal(lastWeek.Id, best.PreviousSessionId);
                Assert.Equal(TimeSpan.FromSeconds(21), best.PreviousBestDuration);
                Assert.Equal(lastWeek.TimeStart, best.PreviousSessionStart!.Value.UtcDateTime);
            });

        var older = Assert.Single((await client.GetFromJsonAsync<RiderSessionDetailDTO>($"{Root}/{lastWeek.Id}"))!.Bests);
        Assert.False(older.IsPersonalBest);
        Assert.Null(older.PreviousSessionId);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/{someoneElse.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/{someoneElse.Id}/entries")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/{someoneElse.Id}/samples")).StatusCode);
    }

    [Fact]
    public async Task Entries_AreOwnInTimeOrderAndFilterByItem()
    {
        await SeedAsync();
        using var client = RiderClient();

        var all = (await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"{Root}/{today.Id}/entries"))!;
        Assert.Equal(4, all.Count);
        Assert.Equal(all.OrderBy(e => e.TimeEnd).Select(e => e.Id), all.Select(e => e.Id));
        var laps = (await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"{Root}/{today.Id}/entries?statisticsItemId={lap.Id}"))!;
        Assert.Equal([20d, 18d, 22d], laps.Select(e => e.Duration.TotalSeconds));
        Assert.Equal(StatisticsEntryInvalidReason.ManuallyInvalidated, laps[1].InvalidReason);
    }

    [Fact]
    public async Task Trend_ListsTheBestPerOwnSessionOldestFirst()
    {
        await SeedAsync();
        using var client = RiderClient();
        var route = $"/api/statistics/me/items/{lap.Id}/session-bests";

        var trend = (await client.GetFromJsonAsync<RiderItemTrendDTO>(route))!;
        Assert.Equal(lap.Id, trend.StatisticsItemId);
        Assert.Equal([lastWeek.Id, today.Id], trend.Sessions.Select(p => p.SessionId));
        Assert.Equal([21d, 20d], trend.Sessions.Select(p => p.BestDuration.TotalSeconds));
        Assert.Equal(today.Id, Assert.Single((await client.GetFromJsonAsync<RiderItemTrendDTO>($"{route}?limit=1"))!.Sessions).SessionId);
        Assert.Empty((await client.GetFromJsonAsync<RiderItemTrendDTO>($"/api/statistics/me/items/{Guid.NewGuid()}/session-bests"))!.Sessions);
        foreach (var query in new[] { "limit=0", "limit=101" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{route}?{query}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/statistics/me/items/{Guid.Empty}/session-bests")).StatusCode);
    }

    [Fact]
    public async Task Samples_AreReturnedInTimeOrder()
    {
        await SeedAsync();
        using var client = RiderClient();

        var samples = (await client.GetFromJsonAsync<RiderSessionSamplesDTO>($"{Root}/{today.Id}/samples"))!;
        Assert.False(samples.Truncated);
        Assert.Equal([12.5, 16.5], samples.Samples.Select(s => s.Speed), (a, b) => Math.Abs(a - b) < 1e-9);
    }

    [Fact]
    public async Task Routes_RequireASignedInRiderAndValidPaging()
    {
        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Root)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Root}/{Guid.NewGuid()}")).StatusCode);

        using var noSubject = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await noSubject.GetAsync(Root)).StatusCode);

        using var client = RiderClient();
        foreach (var query in new[] { "offset=-1", "pageSize=0", "pageSize=101", $"facilityId={Guid.Empty}",
                     "from=2026-11-28T00:00:00Z&to=2026-11-27T00:00:00Z" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Root}?{query}")).StatusCode);
    }

    [Fact]
    public async Task SelectedItems_AreSavedPerRiderInOrderAndValidated()
    {
        await SeedAsync();
        using var client = RiderClient();
        const string items = "/api/statistics/me/session-items";
        Assert.Empty((await client.GetFromJsonAsync<RiderSessionItemsDTO>(items))!.StatisticsItemIds);

        var saved = await client.PutAsJsonAsync(items, new RiderSessionItemsDTO([lap.Id, flying.Id]));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal([lap.Id, flying.Id], (await client.GetFromJsonAsync<RiderSessionItemsDTO>(items))!.StatisticsItemIds);
        await client.PutAsJsonAsync(items, new RiderSessionItemsDTO([flying.Id]));
        Assert.Equal([flying.Id], (await client.GetFromJsonAsync<RiderSessionItemsDTO>(items))!.StatisticsItemIds);

        using var other = factory.CreateClient();
        other.DefaultRequestHeaders.Add("X-Test-Subject", Other.ToString());
        Assert.Empty((await other.GetFromJsonAsync<RiderSessionItemsDTO>(items))!.StatisticsItemIds);

        foreach (var invalid in new[] { new RiderSessionItemsDTO([Guid.NewGuid()]), new RiderSessionItemsDTO([lap.Id, lap.Id]),
                     new RiderSessionItemsDTO([Guid.Empty]), new RiderSessionItemsDTO(Enumerable.Range(0, 51).Select(_ => lap.Id).ToList()) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(items, invalid)).StatusCode);
        Assert.Equal([flying.Id], (await client.GetFromJsonAsync<RiderSessionItemsDTO>(items))!.StatisticsItemIds);
    }

    private HttpClient RiderClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", Rider.ToString());
        return client;
    }

    private async Task SeedAsync()
    {
        var lapConfig = Config(lap);
        var flyingConfig = Config(flying);
        var rider = new StatsProfile { UserId = Rider, ProfileName = "Me", IsPublic = false };
        var other = new StatsProfile { UserId = Other, ProfileName = "Someone", IsPublic = true };
        var start = today.TimeStart;
        entries.AddRange([
            Entry(today, lap, lapConfig, rider, start.AddMinutes(1), 20),
            Entry(today, lap, lapConfig, rider, start.AddMinutes(2), 18, valid: false),
            Entry(today, flying, flyingConfig, rider, start.AddMinutes(3), 12),
            Entry(today, lap, lapConfig, rider, start.AddMinutes(4), 22),
            Entry(today, lap, lapConfig, other, start.AddMinutes(30), 15), // after an ownership change inside the session
            Entry(lastWeek, lap, lapConfig, rider, lastWeek.TimeStart.AddMinutes(1), 21),
            Entry(someoneElse, lap, lapConfig, other, someoneElse.TimeStart.AddMinutes(1), 19)
        ]);
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.AddRange(today, warmUp, lastWeek, someoneElse);
        storage.AddRange(entries);
        storage.AddRange(Sample(today, start.AddSeconds(30), 250 / 16.5, 250), Sample(today, start, 20, 250));
        await storage.SaveChangesAsync();
    }

    private static RidingSession Session(Guid owner, DateTime start, int validEntries) => new()
    {
        Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = Facility, StartPassingId = Guid.NewGuid(),
        EndPassingId = Guid.NewGuid(), TimeStart = start, TimeEnd = start.AddMinutes(40), PassingCount = 10, SampleCount = 9,
        DistanceMetres = 1000, MovingTime = TimeSpan.FromMinutes(2), MaxSpeed = 16.5, ValidEntryCount = validEntries,
        StatsProfileUserId = owner
    };

    private static SimpleStatisticsItemConfig Config(StatisticsItem item) => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = item, CoursePointStart = Guid.NewGuid(), CoursePointEnd = Guid.NewGuid()
    };

    private static StatisticsEntry Entry(RidingSession session, StatisticsItem item, StatisticsItemConfig config,
        StatsProfile profile, DateTime end, double seconds, bool valid = true) => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = item, StatisticsItemConfig = config, StatsProfile = profile,
        TransponderId = session.TransponderId, FacilityId = session.FacilityId, SessionId = session.Id,
        TimeStart = end.AddSeconds(-seconds), TimeEnd = end, Duration = TimeSpan.FromSeconds(seconds),
        Speed = item.Distance / seconds, DistanceMetres = item.Distance, IsValid = valid,
        InvalidReason = valid ? null : StatisticsEntryInvalidReason.ManuallyInvalidated
    };

    private static Sample Sample(RidingSession session, DateTime start, double seconds, double metres) => new()
    {
        Id = Guid.NewGuid(), StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(), SessionId = session.Id,
        TransponderId = session.TransponderId, FacilityId = session.FacilityId, CoursePointStartId = Guid.NewGuid(),
        CoursePointEndId = Guid.NewGuid(), TimeStart = start, TimeEnd = start.AddSeconds(seconds),
        Duration = TimeSpan.FromSeconds(seconds), Distance = metres, Speed = metres / seconds
    };
}

using VeloTime.Module.Facilities.Interface.Sports;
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
    private readonly RidingSession lastWeek = WithSport(Session(Rider, Now.AddDays(-7), 1), SportType.LongTrackSkating);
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
        Assert.Equal(["TrackCycling", "LongTrackSkating"], page.Sessions.Select(s => s.Sport));

        var paged = (await client.GetFromJsonAsync<RiderSessionsPageDTO>($"{Root}?pageSize=1"))!;
        Assert.Equal(today.Id, Assert.Single(paged.Sessions).Id);
        Assert.Equal(1, paged.NextOffset);
        var since = Uri.EscapeDataString(Now.AddDays(-1).ToString("O"));
        Assert.Equal(today.Id, Assert.Single((await client.GetFromJsonAsync<RiderSessionsPageDTO>($"{Root}?from={since}"))!.Sessions).Id);
        var empty = Guid.NewGuid();
        factory.Visibility.WebsiteUntil[empty] = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Empty((await client.GetFromJsonAsync<RiderSessionsPageDTO>($"{Root}?facilityId={empty}"))!.Sessions);
    }

    [Fact]
    public async Task Detail_TellsWhichPeriodsOfTheSessionDoNotCountOnLeaderboards()
    {
        await SeedAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            LeaderboardExclusion Period(string reason, Guid facility, DateTime from, DateTime to) => new()
            {
                Id = Guid.NewGuid(), FacilityId = facility, Kind = LeaderboardExclusionKind.Race, Reason = reason, StartsAtUtc = from, EndsAtUtc = to
            };
            storage.AddRange(Period("Club race", today.FacilityId, today.TimeStart.AddMinutes(-30), today.TimeStart.AddMinutes(10)),
                Period("Just before", today.FacilityId, today.TimeStart.AddMinutes(-30), today.TimeStart),
                Period("Elsewhere", Guid.NewGuid(), today.TimeStart, today.TimeEnd));
            foreach (var entry in storage.Set<StatisticsEntry>().Where(e => e.SessionId == today.Id).ToList())
                entry.LeaderboardExclusion = LeaderboardExclusionKind.Race;
            await storage.SaveChangesAsync();
        }
        using var client = RiderClient();

        var detail = (await client.GetFromJsonAsync<RiderSessionDetailDTO>($"{Root}/{today.Id}"))!;
        Assert.Equal("Club race", Assert.Single(detail.LeaderboardExclusions).Reason);
        // The rider's own best stays their best, with the reason it does not rank.
        Assert.All(detail.Bests, best => Assert.Equal(LeaderboardExclusionKind.Race, best.BestLeaderboardExclusion));
        Assert.Contains(detail.Bests, best => best.IsPersonalBest);
        Assert.All((await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"{Root}/{today.Id}/entries"))!,
            entry => Assert.Equal(LeaderboardExclusionKind.Race, entry.LeaderboardExclusion));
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
    public async Task ASessionThatChangedHandsShowsTheOwnersPartOnly()
    {
        await SeedAsync();
        var start = today.TimeStart;
        var next = Session(Rider, Now.AddHours(-5), 1); // only the next owner has a result in it
        next.OwnedUntil = next.TimeStart.AddMinutes(1);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var stored = storage.Set<RidingSession>().Single(s => s.Id == today.Id);
            stored.OwnedUntil = start.AddMinutes(20);
            stored.TimeEnd = start.AddMinutes(70); // into the next hour, which only the next owner rode in
            storage.AddRange(new[] { 0, 1 }.Select(hour => new FacilityConditionsHour
                { FacilityId = Facility, HourStart = start.AddHours(hour), AirDensity = 1.2, SyncedAtUtc = Now }));
            // Faster and later: the next owner's splits.
            storage.AddRange(Sample(today, start.AddMinutes(30), 10, 250), Sample(today, start.AddMinutes(39), 60, 250), next);
            var other = storage.Set<StatsProfile>().Single(p => p.UserId == Other);
            var config = storage.Set<SimpleStatisticsItemConfig>().Single(c => c.Id == lapConfig!.Id);
            var item = storage.Set<StatisticsItem>().Single(i => i.Id == lap.Id);
            storage.Add(Entry(next, item, config, other, next.TimeStart.AddMinutes(30), 19));
            // The transponder came back: the rider's own again, but after the end of their part.
            storage.Add(Entry(today, item, config, storage.Set<StatsProfile>().Single(p => p.UserId == Rider), start.AddMinutes(38), 17));
            await storage.SaveChangesAsync();
        }

        using var own = RiderClient();
        using var coach = CoachClient(Rider);
        foreach (var (client, root) in new[] { (own, Root), (coach, $"/api/statistics/riders/{Rider}/riding-sessions") })
        {
            var listed = (await client.GetFromJsonAsync<RiderSessionsPageDTO>(root))!.Sessions;
            Assert.Equal([today.Id, lastWeek.Id], listed.Select(s => s.Id));
            var detail = (await client.GetFromJsonAsync<RiderSessionDetailDTO>($"{root}/{today.Id}"))!.Session;
            foreach (var session in new[] { listed[0], detail })
            {
                Assert.Equal(start.AddSeconds(30 + 250 / 16.5), session.TimeEnd.UtcDateTime, TimeSpan.FromMilliseconds(1));
                Assert.Equal((500d, 3), (session.DistanceMetres, session.ValidEntryCount));
                Assert.Equal(16.5, session.MaxSpeed!.Value, 9);
            }
            Assert.Equal(1, (await client.GetFromJsonAsync<RiderSessionConditionsDTO>($"{root}/{today.Id}/conditions"))!.Hours);
            var entered = (await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"{root}/{today.Id}/entries"))!;
            Assert.Equal([20d, 18d, 12d, 22d], entered.Select(e => e.Duration.TotalSeconds));
            var after = Uri.EscapeDataString(start.AddMinutes(25).ToString("O")); // only the next owner rode then
            Assert.Empty((await client.GetFromJsonAsync<RiderSessionsPageDTO>($"{root}?from={after}"))!.Sessions);
            var samples = (await client.GetFromJsonAsync<RiderSessionSamplesDTO>($"{root}/{today.Id}/samples"))!;
            Assert.Equal(2, samples.Samples.Count);
            var sets = (await client.GetFromJsonAsync<RiderSessionSetsDTO>($"{root}/{today.Id}/sets"))!;
            Assert.All(sets.Sets, set => Assert.True(set.End.UtcDateTime <= start.AddMinutes(20)));
            Assert.NotEmpty(sets.Sets);
        }
    }

    [Fact]
    public async Task IsLap_FollowsTheCourseLayoutDistanceModeNotTheName()
    {
        // A renamed course-layout lap is the lap; a fixed-distance item named "Lap" is not.
        var runde = new StatisticsItem { Id = Guid.NewGuid(), Name = "Runde", Distance = 250, DistanceMode = StatisticsDistanceMode.CourseLayout };
        var session = Session(Rider, Now.AddHours(-5), 2);
        var rider = new StatsProfile { UserId = Rider, ProfileName = "Me", IsPublic = false };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(session);
            storage.AddRange(Entry(session, runde, Config(runde), rider, session.TimeStart.AddMinutes(1), 20),
                Entry(session, lap, Config(lap), rider, session.TimeStart.AddMinutes(2), 21));
            await storage.SaveChangesAsync();
        }
        using var client = RiderClient();

        var listed = Assert.Single((await client.GetFromJsonAsync<RiderSessionsPageDTO>(Root))!.Sessions, s => s.Id == session.Id);
        Assert.Equal([("Lap", false), ("Runde", true)], listed.Items.Select(i => (i.Name, i.IsLap)).OrderBy(i => i.Name));
        var detail = (await client.GetFromJsonAsync<RiderSessionDetailDTO>($"{Root}/{session.Id}"))!;
        Assert.Equal([("Lap", false), ("Runde", true)], detail.Bests.Select(b => (b.Name, b.IsLap)).OrderBy(b => b.Name));
        Assert.Equal([("Lap", false), ("Runde", true)], detail.Session.Items.Select(i => (i.Name, i.IsLap)).OrderBy(i => i.Name));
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
        // from/to keep the sessions that overlap the range, either end open.
        var dayAgo = Uri.EscapeDataString(Now.AddDays(-1).ToString("O"));
        Assert.Equal(today.Id, Assert.Single((await client.GetFromJsonAsync<RiderItemTrendDTO>($"{route}?from={dayAgo}"))!.Sessions).SessionId);
        Assert.Equal(lastWeek.Id, Assert.Single((await client.GetFromJsonAsync<RiderItemTrendDTO>($"{route}?to={dayAgo}"))!.Sessions).SessionId);
        foreach (var query in new[] { "limit=0", "limit=101", $"from={dayAgo}&to={dayAgo}" })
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
        Assert.All(samples.Samples, s => Assert.Equal(250, s.ClosedLoopDistanceMetres));
        // Exports place samples on the layout's map outline from these (docs/track-map-plan.md).
        Assert.All(samples.Samples, s =>
        {
            Assert.Equal(LayoutId, s.CourseLayoutId);
            Assert.NotNull(s.CoursePointStartId);
            Assert.NotNull(s.CoursePointEndId);
        });
    }

    [Fact]
    public async Task Samples_InARangeKeepOnlyThoseWhollyInsideIt()
    {
        await SeedAsync();
        using var client = RiderClient();
        string At(double seconds) => Uri.EscapeDataString(new DateTimeOffset(today.TimeStart.AddSeconds(seconds), TimeSpan.Zero).ToString("O"));

        var first = (await client.GetFromJsonAsync<RiderSessionSamplesDTO>($"{Root}/{today.Id}/samples?from={At(0)}&to={At(20)}"))!;
        Assert.Equal([12.5], first.Samples.Select(s => s.Speed));
        var second = (await client.GetFromJsonAsync<RiderSessionSamplesDTO>($"{Root}/{today.Id}/samples?from={At(10)}"))!;
        Assert.Equal([16.5], second.Samples.Select(s => Math.Round(s.Speed, 9)));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Root}/{today.Id}/samples?from={At(20)}&to={At(0)}")).StatusCode);
    }

    [Fact]
    public async Task Sets_SummariseTheSessionWithoutItsSamples()
    {
        await SeedAsync();
        using var client = RiderClient();

        var view = (await client.GetFromJsonAsync<RiderSessionSetsDTO>($"{Root}/{today.Id}/sets"))!;
        var set = Assert.Single(view.Sets);
        Assert.Equal(1, set.Number);
        Assert.Equal(new DateTimeOffset(today.TimeStart, TimeSpan.Zero), set.Start);
        Assert.Equal(new DateTimeOffset(today.TimeStart.AddSeconds(30 + 250 / 16.5), TimeSpan.Zero), set.End, TimeSpan.FromMilliseconds(1)); // PostgreSQL keeps microseconds
        Assert.Equal(500, set.DistanceMetres);
        Assert.Equal(16.5, set.MaxSpeed!.Value, 9);
        Assert.Null(set.BreakBefore);
        Assert.Equal(2, set.SampleCount);
        Assert.Equal([12.5, 16.5], set.Speed.Select(p => Math.Round(p.Speed, 9)));
        Assert.Empty(view.Flying); // the gap between the samples breaks the run, and 250 m is short of 500 m
        Assert.False(view.Truncated);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/{someoneElse.Id}/sets")).StatusCode);
    }

    [Fact]
    public async Task Parts_OfAMultiResultAreItsLapsInsideIt()
    {
        await SeedAsync();
        // Two laps (ending at 1 and 2 minutes) make a 500 m; the lap at 4 minutes is outside it.
        var twoLaps = new StatisticsItem { Id = Guid.NewGuid(), Name = "500 m", Distance = 500 };
        var start = today.TimeStart;
        StatisticsEntry multiEntry;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Attach(lapConfig!);
            storage.Attach(riderProfile!);
            var multi = new MultiStatisticsItemConfig
            {
                Id = Guid.NewGuid(), StatisticsItem = twoLaps, ParentConfig = lapConfig!, ParentConfigId = lapConfig!.Id, Repetitions = 2
            };
            multiEntry = Entry(today, twoLaps, multi, riderProfile!, start.AddMinutes(2), 80);
            storage.AddRange(multi, multiEntry);
            await storage.SaveChangesAsync();
        }
        using var client = RiderClient();

        var entries = (await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"{Root}/{today.Id}/entries"))!;
        Assert.Equal(2, entries.Single(e => e.Id == multiEntry.Id).PartCount);
        Assert.All(entries.Where(e => e.Id != multiEntry.Id), e => Assert.Null(e.PartCount));

        var parts = (await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"{Root}/{today.Id}/entries/{multiEntry.Id}/parts"))!;
        Assert.Equal([20d, 18d], parts.Select(p => p.Duration.TotalSeconds));
        Assert.Equal([true, false], parts.Select(p => p.IsValid));
        Assert.All(parts, p => Assert.Equal(lap.Id, p.StatisticsItemId));

        var lapEntry = entries.First(e => e.StatisticsItemId == lap.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/{today.Id}/entries/{lapEntry.Id}/parts")).StatusCode); // not a Multi
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/{lastWeek.Id}/entries/{multiEntry.Id}/parts")).StatusCode); // another session
        using var coach = CoachClient(Rider);
        var coached = (await coach.GetFromJsonAsync<List<RiderSessionEntryDTO>>(
            $"/api/statistics/riders/{Rider}/riding-sessions/{today.Id}/entries/{multiEntry.Id}/parts"))!;
        Assert.Equal(parts.Select(p => p.Id), coached.Select(p => p.Id));
        using var stranger = CoachClient(Other);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await stranger.GetAsync($"/api/statistics/riders/{Rider}/riding-sessions/{today.Id}/entries/{multiEntry.Id}/parts")).StatusCode);
    }

    [Fact]
    public async Task RecentFacilities_ListOwnFacilitiesFromTheLast30DaysMostRecentFirst()
    {
        var now = DateTime.UtcNow;
        var near = Guid.NewGuid();
        var nearer = Guid.NewGuid();
        var old = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.AddRange(
                At(Session(Rider, now.AddDays(-10), 1), near),
                At(Session(Rider, now.AddDays(-3), 1), nearer),
                At(Session(Rider, now.AddDays(-20), 1), nearer),
                At(Session(Rider, now.AddDays(-40), 1), old),
                At(Session(Rider, now.AddDays(-1), 1), hidden),
                At(Session(Other, now.AddHours(-1), 1), Guid.NewGuid()));
            await storage.SaveChangesAsync();
        }
        factory.Visibility.Hide(hidden);
        using var client = RiderClient();

        var recent = (await client.GetFromJsonAsync<RiderRecentFacilitiesDTO>("/api/statistics/me/recent-facilities"))!;

        Assert.Equal([nearer, near], recent.FacilityIds);
        Assert.Equal(30, recent.Days);
        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/statistics/me/recent-facilities")).StatusCode);
    }

    private static RidingSession WithSport(RidingSession session, SportType sport)
    {
        session.SportType = sport;
        return session;
    }

    private static RidingSession At(RidingSession session, Guid facility)
    {
        session.FacilityId = facility;
        return session;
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

    [Fact]
    public async Task RiderRoutes_ReturnTheSameDataAsMeForTheRiderThemselfAndTheirCoach()
    {
        await SeedAsync();
        using var own = RiderClient();
        await own.PutAsJsonAsync("/api/statistics/me/session-items", new RiderSessionItemsDTO([lap.Id]));
        using var coach = CoachClient(Rider);
        var riderRoot = $"/api/statistics/riders/{Rider}";

        foreach (var client in new[] { own, coach })
        {
            var profile = (await client.GetFromJsonAsync<RiderProfileDTO>($"{riderRoot}/profile"))!;
            Assert.Equal(new RiderProfileDTO(Rider, "Me", false), profile);
            foreach (var (me, rider) in new[]
                     {
                         ("/api/statistics/me/session-items", $"{riderRoot}/session-items"),
                         ($"/api/statistics/me/items/{lap.Id}/session-bests?limit=1", $"{riderRoot}/items/{lap.Id}/session-bests?limit=1"),
                         ($"{Root}?pageSize=1", $"{riderRoot}/riding-sessions?pageSize=1"),
                         ($"{Root}?facilityId={Facility}", $"{riderRoot}/riding-sessions?facilityId={Facility}"),
                         ($"{Root}/{today.Id}", $"{riderRoot}/riding-sessions/{today.Id}"),
                         ($"{Root}/{today.Id}/entries?statisticsItemId={lap.Id}", $"{riderRoot}/riding-sessions/{today.Id}/entries?statisticsItemId={lap.Id}"),
                         ($"{Root}/{today.Id}/samples", $"{riderRoot}/riding-sessions/{today.Id}/samples"),
                         ($"{Root}/{today.Id}/samples?from={Uri.EscapeDataString(today.TimeStart.ToString("O"))}", $"{riderRoot}/riding-sessions/{today.Id}/samples?from={Uri.EscapeDataString(today.TimeStart.ToString("O"))}"),
                         ($"{Root}/{today.Id}/sets", $"{riderRoot}/riding-sessions/{today.Id}/sets"),
                     })
            {
                var expected = await own.GetAsync(me);
                var actual = await client.GetAsync(rider);
                Assert.Equal(HttpStatusCode.OK, actual.StatusCode);
                Assert.Equal("no-store", actual.Headers.CacheControl?.ToString());
                Assert.Equal(await expected.Content.ReadAsStringAsync(), await actual.Content.ReadAsStringAsync());
            }
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{riderRoot}/riding-sessions/{someoneElse.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{riderRoot}/riding-sessions?pageSize=0")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{riderRoot}/items/{lap.Id}/session-bests?limit=0")).StatusCode);
        }

        // A coach of another rider has no profile there to read.
        using var unknownCoach = CoachClient(Guid.Parse("7dac5020-3e4f-4071-8bcd-2e3f4a5b6c7d"));
        Assert.Equal(HttpStatusCode.NotFound,
            (await unknownCoach.GetAsync("/api/statistics/riders/7dac5020-3e4f-4071-8bcd-2e3f4a5b6c7d/profile")).StatusCode);
    }

    [Fact]
    public async Task RiderRoutes_ForbidOtherUsersPlatformAdminsAndCoachesOfAnotherRider()
    {
        await SeedAsync();
        var riderRoot = $"/api/statistics/riders/{Rider}";
        var routes = new[]
        {
            $"{riderRoot}/profile", $"{riderRoot}/session-items", $"{riderRoot}/items/{lap.Id}/session-bests",
            $"{riderRoot}/riding-sessions", $"{riderRoot}/riding-sessions/{today.Id}",
            $"{riderRoot}/riding-sessions/{today.Id}/entries", $"{riderRoot}/riding-sessions/{today.Id}/samples",
            $"{riderRoot}/riding-sessions/{today.Id}/sets"
        };

        using var other = factory.CreateClient();
        other.DefaultRequestHeaders.Add("X-Test-Subject", Other.ToString());
        using var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Test-Subject", Other.ToString());
        admin.DefaultRequestHeaders.Add("X-Test-Role", "velotime-admin");
        using var platformGrant = factory.CreateClient();
        platformGrant.DefaultRequestHeaders.Add("X-Test-Subject", Other.ToString());
        platformGrant.DefaultRequestHeaders.Add("X-Test-Grant", "rider.view|platform|");
        using var coachOfOther = CoachClient(Other);
        using var noSubject = factory.CreateClient();
        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");

        foreach (var route in routes)
        {
            foreach (var client in new[] { other, admin, platformGrant, coachOfOther, noSubject })
                Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.MethodNotAllowed,
            (await CoachClient(Rider).PutAsJsonAsync($"{riderRoot}/session-items", new RiderSessionItemsDTO([lap.Id]))).StatusCode);
    }

    /// <summary>A user other than the rider holding a coach grant (rider.view) on <paramref name="rider"/>.</summary>
    private HttpClient CoachClient(Guid rider)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", "8ebd6131-4f50-4182-9cde-3f4a5b6c7d8e");
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"rider.view|rider|{rider:D}");
        return client;
    }

    private HttpClient RiderClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", Rider.ToString());
        return client;
    }

    private SimpleStatisticsItemConfig? lapConfig;
    private StatsProfile? riderProfile;

    private async Task SeedAsync()
    {
        var lapConfig = this.lapConfig = Config(lap);
        var flyingConfig = Config(flying);
        var rider = riderProfile = new StatsProfile { UserId = Rider, ProfileName = "Me", IsPublic = false };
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
        TransponderId = session.TransponderId, Facility = new() { Id = session.FacilityId }, SessionId = session.Id,
        TimeStart = end.AddSeconds(-seconds), TimeEnd = end, Duration = TimeSpan.FromSeconds(seconds),
        Speed = item.Distance / seconds, DistanceMetres = item.Distance, IsValid = valid,
        InvalidReason = valid ? null : StatisticsEntryInvalidReason.ManuallyInvalidated,
        // PostgreSQL's ck_statistics_entry_validity requires who and when for manual invalidation.
        ManualInvalidationChangedByUserId = valid ? null : Guid.NewGuid(),
        ManualInvalidationChangedAtUtc = valid ? null : new DateTimeOffset(end, TimeSpan.Zero)
    };

    private static Sample Sample(RidingSession session, DateTime start, double seconds, double metres) => new()
    {
        Id = Guid.NewGuid(), StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(), SessionId = session.Id,
        TransponderId = session.TransponderId, CoursePointStartId = Guid.NewGuid(),
        CoursePointEndId = Guid.NewGuid(), TimeStart = start, TimeEnd = start.AddSeconds(seconds),
        Duration = TimeSpan.FromSeconds(seconds), Distance = metres, Speed = metres / seconds, ClosedLoopDistanceMetres = 250,
        CourseLayoutId = LayoutId
    };

    private static readonly Guid LayoutId = Guid.Parse("1a700000-0000-4000-8000-0000000000a1");
}

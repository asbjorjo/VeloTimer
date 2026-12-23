using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Pacing;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Race pace from a rider's own efforts and the race effort marks (api/race-pace-contract.md).</summary>
public sealed class RacePaceEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private const string Coach = "8ebd6131-4f50-4182-9cde-3f4a5b6c7d8f";
    private static readonly DateTime Now = DateTime.UtcNow;
    private readonly Guid rider = Guid.NewGuid();
    private readonly Guid facility = Guid.NewGuid();
    private readonly StatisticsItem pursuit = new() { Id = Guid.NewGuid(), Name = "3000 m", Distance = 3000 };
    private Guid config;

    public async Task InitializeAsync()
    {
        await factory.InitializeDatabaseAsync();
        await UseAsync(async storage =>
        {
            var simple = new SimpleStatisticsItemConfig { Id = Guid.NewGuid(), StatisticsItem = pursuit, CoursePointStart = Guid.NewGuid(), CoursePointEnd = Guid.NewGuid() };
            storage.Add(simple);
            storage.Add(new StatsProfile { UserId = rider, ProfileName = "Rider", IsPublic = false });
            await storage.SaveChangesAsync();
            config = simple.Id;
        });
    }

    public Task DisposeAsync()
    {
        factory.Visibility.Reset();
        factory.Courses.Failure = null;
        return Task.CompletedTask;
    }

    [Fact]
    public async Task The_best_three_efforts_are_moved_to_the_races_air()
    {
        await SeedAsync(3, 240);
        await SeedAsync(10, 243, density: 1.22);
        await SeedAsync(20, 246);
        var fourth = await SeedAsync(30, 252);
        await SeedAsync(120, 200); // too long ago
        using var client = Client(rider.ToString());

        var same = await ReadAsync(client, "referenceAirDensity=1.2");

        Assert.Null(same.NoneReason);
        Assert.Equal((RaceStarts.Flying, 3000d, 250d), (same.Start, same.DistanceMetres, same.LapMetres));
        Assert.Equal(3, same.Efforts.Count(e => e.Used));
        Assert.DoesNotContain(same.Efforts, e => e.EntryId == fourth);
        // An effort's own air as the race's air gives back its own time.
        Assert.Equal(240, same.Efforts[0].MovedDuration!.Value.TotalSeconds, 5);
        Assert.Equal(RacePace.Move(243, 1.22, 1.2, 3000, false), same.Efforts[1].MovedDuration!.Value.TotalSeconds, 5);
        Assert.Equal(same.Efforts.Average(e => e.MovedDuration!.Value.TotalSeconds), same.Expected!.Value.TotalSeconds, 5);
        Assert.Equal(same.Expected.Value.TotalSeconds - 243, same.AirEffectSeconds!.Value, 5);
        Assert.True(same.RangeFrom < same.Expected && same.Expected < same.RangeTo);
        Assert.Equal(12, same.Splits.Count);
        Assert.Equal(same.Expected, same.Splits[^1].Time);
        Assert.Equal(same.Expected.Value.Ticks, same.Splits.Sum(s => s.Lap.Ticks));

        var thin = await ReadAsync(client, "referenceAirDensity=1.1");
        Assert.True(thin.Expected < same.Expected);
        Assert.True(thin.AirEffectSeconds < 0);
    }

    [Fact]
    public async Task A_track_we_do_not_have_is_given_by_its_air_and_lap()
    {
        await SeedAsync(3, 240);
        using var client = Client(rider.ToString());

        // 1887 m up, as Aguascalientes, on a 200 m track.
        var away = await ReadAsync(client, "referenceElevation=1887&referenceTemperature=297.15&lapMetres=200");
        Assert.Null(away.NoneReason);
        Assert.Null(away.TrackId);
        Assert.Equal("Custom", away.Reference!.Kind);
        Assert.InRange(away.Reference.AirDensity!.Value, 0.92, 0.97);
        Assert.InRange(away.Expected!.Value.TotalSeconds, 218, 224);
        Assert.Equal((200d, 15), (away.LapMetres, away.Splits.Count));

        // Without a lap length, the lap of the rider's own efforts.
        Assert.Equal(250, (await ReadAsync(client, "referenceAirDensity=1.0")).LapMetres);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url("referenceTemperature=297.15"))).StatusCode);
    }

    [Fact]
    public async Task Own_air_can_go_with_a_track_we_have()
    {
        await SeedAsync(3, 240);
        factory.Visibility.WebsiteUntil[facility] = DateTimeOffset.UtcNow.AddDays(1);
        using var client = Client(rider.ToString());
        var pace = await ReadAsync(client, $"trackId={facility}&referenceAirDensity=1.15");
        Assert.Equal((facility, 250d, 1.15), (pace.TrackId, pace.LapMetres, pace.Reference!.AirDensity));
        // Facilities unreachable: the efforts' own lap.
        factory.Courses.Failure = new HttpRequestException("down");
        Assert.Equal(250, (await ReadAsync(client, $"trackId={facility}&referenceAirDensity=1.15")).LapMetres);
    }

    [Fact]
    public async Task Efforts_that_tell_little_are_passed_over_with_a_reason_and_can_be_added()
    {
        var drafted = await SeedAsync(2, 225, ahead: 12);
        var paced = await SeedAsync(4, 226, derny: true);
        var airless = await SeedAsync(6, 227, density: null);
        var outdoor = await SeedAsync(8, 228, environment: "Outdoor");
        var gappy = await SeedAsync(9, 229, samples: false);
        var clear = await SeedAsync(10, 240, ahead: 1); // passed somebody once
        using var client = Client(rider.ToString());

        var pace = await ReadAsync(client, "referenceAirDensity=1.2");

        Assert.Equal(new Dictionary<Guid, string?>
        {
            [clear] = null, [drafted] = RaceEffortReasons.Drafting, [paced] = RaceEffortReasons.Derny,
            [airless] = RaceEffortReasons.AirDensity, [outdoor] = RaceEffortReasons.Outdoor, [gappy] = RaceEffortReasons.Incomplete
        }.OrderBy(e => e.Key), pace.Efforts.ToDictionary(e => e.EntryId, e => e.Reason).OrderBy(e => e.Key));
        Assert.Equal(clear, pace.Efforts[0].EntryId);
        Assert.Equal(240, pace.Expected!.Value.TotalSeconds, 5);
        Assert.Null(pace.Efforts.Single(e => e.EntryId == airless).MovedDuration);

        var added = await ReadAsync(client, $"referenceAirDensity=1.2&include={drafted}&include={airless}");
        Assert.Equal((225 + 240) / 2.0, added.Expected!.Value.TotalSeconds, 5);
        Assert.Equal(RaceEffortReasons.AirDensity, added.Efforts.Single(e => e.EntryId == airless).Reason);

        var none = await ReadAsync(client, $"referenceAirDensity=1.2&exclude={clear}");
        Assert.Equal(NoRacePaceReasons.NoEfforts, none.NoneReason);
        Assert.Null(none.Expected);
        Assert.Empty(none.Splits);
        Assert.Equal(RaceEffortReasons.Excluded, none.Efforts.Single(e => e.EntryId == clear).Reason);
    }

    [Fact]
    public async Task Standing_and_flying_starts_are_kept_apart()
    {
        var flying = await SeedAsync(3, 240);
        var standing = await SeedAsync(5, 249, standing: true);
        using var client = Client(rider.ToString());

        var chosen = await ReadAsync(client, "referenceAirDensity=1.2"); // standing first
        Assert.Equal((RaceStarts.Standing, 1), (chosen.Start, chosen.OtherStartEfforts));
        Assert.Equal(standing, Assert.Single(chosen.Efforts, e => e.Used).EntryId);
        Assert.Equal(RaceEffortReasons.OtherStart, chosen.Efforts.Single(e => e.EntryId == flying).Reason);
        Assert.Equal(249, chosen.Expected!.Value.TotalSeconds, 5);
        // Its own opening: a first lap 9 s over the rest.
        Assert.Equal(9, (chosen.Splits[0].Lap - chosen.Splits[^1].Lap).TotalSeconds, 4);

        var asked = await ReadAsync(client, "referenceAirDensity=1.2&start=Flying&target=235");
        Assert.Equal((flying, TimeSpan.FromSeconds(235), true),
            (Assert.Single(asked.Efforts, e => e.Used).EntryId, asked.Splits[^1].Time, asked.TargetOutsideRange));
        Assert.False((await ReadAsync(client, "referenceAirDensity=1.2&start=Flying&target=239")).TargetOutsideRange);
    }

    [Fact]
    public async Task Marked_races_come_first_and_count_for_a_year()
    {
        var training = await SeedAsync(3, 240);
        var race = await SeedAsync(200, 244, ahead: 12); // behind somebody, but the rider says it was a race
        using var client = Client(rider.ToString());
        using var coach = Client(Coach, $"rider.view|rider|{rider:D}");
        Assert.DoesNotContain((await ReadAsync(client, "referenceAirDensity=1.2")).Efforts, e => e.EntryId == race);

        Assert.Equal(HttpStatusCode.NoContent, (await coach.PutAsync(MarkUrl(race, coached: true), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(MarkUrl(race), null)).StatusCode); // twice is once
        var pace = await ReadAsync(client, "referenceAirDensity=1.2");
        Assert.Equal([race, training], pace.Efforts.Select(e => e.EntryId));
        Assert.Equal([true, false], pace.Efforts.Select(e => e.Race));
        Assert.All(pace.Efforts, e => Assert.True(e.Used));

        // The mark follows the effort when a recompute replaces the entry.
        var replaced = Guid.NewGuid();
        await UseAsync(async storage =>
        {
            Assert.Equal(rider, (await storage.Set<RaceEffortMark>().SingleAsync(m => m.UserId == rider)).MarkedByUserId);
            await storage.Set<StatisticsEntry>().Where(e => e.Id == race).ExecuteUpdateAsync(e => e.SetProperty(x => x.Id, replaced));
        });
        race = replaced;
        Assert.True((await ReadAsync(client, "referenceAirDensity=1.2")).Efforts.Single(e => e.EntryId == race).Race);

        Assert.Equal(HttpStatusCode.NoContent, (await coach.DeleteAsync(MarkUrl(race, coached: true))).StatusCode);
        Assert.DoesNotContain((await ReadAsync(client, "referenceAirDensity=1.2")).Efforts, e => e.EntryId == race);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsync(MarkUrl(Guid.NewGuid()), null)).StatusCode);
    }

    [Fact]
    public async Task Only_the_rider_and_their_coach_read_and_mark()
    {
        var effort = await SeedAsync(3, 240, ahead: 12);
        using var client = Client(rider.ToString());
        using var coach = Client(Coach, $"rider.view|rider|{rider:D}");
        using var stranger = Client(Guid.NewGuid().ToString());
        var query = "referenceAirDensity=1.2";

        var response = await client.GetAsync(Url(query));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(await response.Content.ReadAsStringAsync(), await coach.GetStringAsync(Url(query, coached: true)));
        Assert.DoesNotContain("ransponder", await client.GetStringAsync(Url(query)));
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(Url(query, coached: true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PutAsync(MarkUrl(effort, coached: true), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.DeleteAsync(MarkUrl(effort, coached: true))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PutAsync(MarkUrl(effort), null)).StatusCode);
        Assert.Empty((await ReadAsync(stranger, query)).Efforts);
    }

    [Fact]
    public async Task Deleting_the_profile_deletes_the_marks()
    {
        var effort = await SeedAsync(3, 240);
        using var client = Client(rider.ToString());
        await client.PutAsync(MarkUrl(effort), null);
        await UseAsync(storage => storage.Set<StatisticsEntry>().ExecuteDeleteAsync());
        using var admin = Client(Guid.NewGuid().ToString(), "statistics.definitions.manage|platform|");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/statistics/profiles/{rider}")).StatusCode);
        await UseAsync(async storage => Assert.False(await storage.Set<RaceEffortMark>().AnyAsync()));
    }

    [Fact]
    public async Task Without_known_air_or_outdoors_there_is_a_reason_and_no_time()
    {
        await SeedAsync(3, 240);
        using var client = Client(rider.ToString());
        // One hour is no average.
        Assert.Equal(NoRacePaceReasons.AirDensity, (await ReadAsync(client, "")).NoneReason);
        Assert.Equal(NoRacePaceReasons.AirDensity, (await ReadAsync(client, $"referenceFacilityId={facility}&referenceConditions=Current")).NoneReason);

        await UseAsync(async storage =>
        {
            for (var hour = 1; hour <= 30; hour++) storage.Add(Hour(Now.AddHours(-hour), 1.18));
            await storage.SaveChangesAsync();
        });
        var average = await ReadAsync(client, "");
        Assert.Equal(("Average", facility, null), (average.Reference!.Conditions, average.TrackId, average.NoneReason));
        Assert.InRange(average.Reference.AirDensity!.Value, 1.18, 1.182);
        Assert.Equal(1.18, (await ReadAsync(client, $"referenceFacilityId={facility}&referenceConditions=Current")).Reference!.AirDensity);

        await UseAsync(storage => storage.Set<FacilityConditionsHour>().ExecuteUpdateAsync(h => h.SetProperty(x => x.Environment, "Outdoor")));
        var windy = await ReadAsync(client, $"trackId={facility}&referenceAirDensity=1.2");
        Assert.Equal((NoRacePaceReasons.Outdoor, null), (windy.NoneReason, windy.Expected));
    }

    [Theory]
    [InlineData("start=Rolling")]
    [InlineData("lapMetres=50")]
    [InlineData("lapMetres=NaN")]
    [InlineData("target=5")]
    [InlineData("referenceAirDensity=9")]
    public async Task Bad_input_is_rejected(string query)
    {
        using var client = Client(rider.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(query))).StatusCode);
    }

    [Fact]
    public async Task Only_pursuit_like_distances_have_a_race_pace()
    {
        var sprint = new StatisticsItem { Id = Guid.NewGuid(), Name = "200 m", Distance = 200 };
        await UseAsync(async storage => { storage.Add(sprint); await storage.SaveChangesAsync(); });
        using var client = Client(rider.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/statistics/me/items/{sprint.Id}/race-pace")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/statistics/me/items/{Guid.NewGuid()}/race-pace")).StatusCode);
    }

    [Fact]
    public async Task A_hidden_track_is_not_read()
    {
        await SeedAsync(3, 240);
        using var client = Client(rider.ToString());
        factory.Visibility.Hide(facility);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await client.GetAsync(Url($"trackId={facility}&referenceAirDensity=1.2"))).StatusCode);
        Assert.Empty((await ReadAsync(client, "referenceAirDensity=1.2")).Efforts);
    }

    private string Url(string query, bool coached = false) => $"/api/statistics/{Root(coached)}/items/{pursuit.Id}/race-pace?{query}";
    private string MarkUrl(Guid entry, bool coached = false) => $"/api/statistics/{Root(coached)}/items/{pursuit.Id}/race-efforts/{entry}";
    private string Root(bool coached) => coached ? $"riders/{rider}" : "me";

    private async Task<RacePaceDTO> ReadAsync(HttpClient client, string query) => (await client.GetFromJsonAsync<RacePaceDTO>(Url(query)))!;

    private FacilityConditionsHour Hour(DateTime time, double? density, string environment = "Indoor") => new()
    {
        FacilityId = facility, HourStart = new DateTime(time.Year, time.Month, time.Day, time.Hour, 0, 0, DateTimeKind.Utc),
        Environment = environment, AirDensity = density, SyncedAtUtc = Now
    };

    /// <summary>A session with one 3,000 m of twelve 250 m laps over two loops, some days ago.</summary>
    /// <param name="ahead">Laps with somebody 2 s ahead.</param>
    /// <param name="standing">9 s of the time go to the first lap.</param>
    private async Task<Guid> SeedAsync(int daysAgo, double seconds, double? density = 1.2, int ahead = 0, bool derny = false, bool standing = false,
        bool samples = true, string environment = "Indoor")
    {
        var start = DateTime.SpecifyKind(Now.Date.AddDays(-daysAgo).AddHours(12), DateTimeKind.Utc);
        var transponder = Guid.NewGuid();
        Guid[] loops = [Guid.NewGuid(), Guid.NewGuid()], points = [Guid.NewGuid(), Guid.NewGuid()];
        var lost = standing ? 9d : 0;
        var half = (seconds - lost) / 24;
        var passings = Enumerable.Range(0, 25).Select(i => new PassingFact
        {
            PassingId = Guid.NewGuid(), TransponderId = transponder, TimingPointId = loops[i % 2],
            Time = start.AddTicks((long)((i * half + (i == 0 ? 0 : i == 1 ? lost * 0.8 : lost)) * TimeSpan.TicksPerSecond))
        }).ToList();
        var end = passings[^1].Time;
        var session = new RidingSession
        {
            Id = Guid.NewGuid(), TransponderId = transponder, FacilityId = facility, StartPassingId = passings[0].PassingId,
            EndPassingId = passings[^1].PassingId, TimeStart = start, TimeEnd = end, PassingCount = 25, SampleCount = 24, DistanceMetres = 3000,
            MovingTime = end - start, MaxSpeed = 13, ValidEntryCount = 1, StatsProfileUserId = rider
        };
        var entry = Guid.NewGuid();
        await UseAsync(async storage =>
        {
            storage.Add(session);
            storage.AddRange(passings);
            if (samples)
                storage.AddRange(passings.Zip(passings.Skip(1)).Select((p, i) => new Sample
                {
                    Id = Guid.NewGuid(), StartPassingId = p.First.PassingId, EndPassingId = p.Second.PassingId, SessionId = session.Id,
                    TransponderId = transponder, CoursePointStartId = points[i % 2], CoursePointEndId = points[(i + 1) % 2],
                    TimeStart = p.First.Time, TimeEnd = p.Second.Time, Duration = p.Second.Time - p.First.Time, Distance = 125,
                    Speed = 125 / (p.Second.Time - p.First.Time).TotalSeconds, ClosedLoopDistanceMetres = 250
                }));
            var other = Guid.NewGuid();
            storage.AddRange(passings.Take(ahead * 2).Select(p => new PassingFact
            {
                PassingId = Guid.NewGuid(), TransponderId = other, TimingPointId = p.TimingPointId, Time = p.Time.AddSeconds(-2)
            }));
            storage.Add(new StatisticsEntry
            {
                Id = entry, StatisticsItem = await storage.Set<StatisticsItem>().SingleAsync(i => i.Id == pursuit.Id),
                StatisticsItemConfig = await storage.Set<SimpleStatisticsItemConfig>().SingleAsync(c => c.Id == config),
                StatsProfile = await storage.Set<StatsProfile>().SingleAsync(p => p.UserId == rider), TransponderId = transponder,
                Facility = await storage.Set<StatisticsFacility>().SingleOrDefaultAsync(f => f.Id == facility) ?? new() { Id = facility },
                SessionId = session.Id, TimeStart = start, TimeEnd = end, Duration = end - start, Speed = 3000 / seconds, DistanceMetres = 3000,
                IsValid = true, DernyPaced = derny
            });
            if (density is not null) storage.Add(Hour(start, density, environment));
            await storage.SaveChangesAsync();
        });
        return entry;
    }

    private async Task UseAsync(Func<StatisticsDbContext, Task> use)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await use(scope.ServiceProvider.GetRequiredService<StatisticsDbContext>());
    }

    private HttpClient Client(string subject, string? grant = null)
    {
        factory.Visibility.WebsiteUntil[facility] = DateTimeOffset.UtcNow.AddDays(1);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
        if (grant is not null) client.DefaultRequestHeaders.Add("X-Test-Grant", grant);
        return client;
    }
}

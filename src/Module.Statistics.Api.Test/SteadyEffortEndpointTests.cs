using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Steady efforts and their drag area, the clear-air check and the rider's private weight
/// (api/device-recording-contract.md "Steady efforts").</summary>
public sealed class SteadyEffortEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private static readonly DateTime Start = new(2026, 12, 20, 18, 30, 0, DateTimeKind.Utc);
    private const string Coach = "8ebd6131-4f50-4182-9cde-3f4a5b6c7d8f";
    private const int Laps = 24;
    private const double LapSeconds = 20;
    private readonly Guid rider = Guid.NewGuid();
    private readonly Guid facility = Guid.NewGuid();

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();
    public Task DisposeAsync()
    {
        factory.Visibility.Reset();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task The_drag_area_needs_the_weight_and_only_the_rider_sees_it()
    {
        var session = await SeedAsync();
        using var client = Client(rider.ToString());
        using var coach = Client(Coach, $"rider.view|rider|{rider:D}");

        var before = await ReadAsync(client, session);
        Assert.Equal((null, DragAreaMissingReasons.TotalMass, null), (before.NoneReason, before.DragAreaMissing, before.TotalMass));
        Assert.Null(Assert.Single(before.Efforts).DragArea);

        Assert.Equal(HttpStatusCode.NoContent, (await SaveAsync(client, session, 85)).StatusCode);

        var response = await client.GetAsync(Own(session));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var after = (await response.Content.ReadFromJsonAsync<SessionSteadyEffortsDTO>())!;
        Assert.Equal(85, after.TotalMass);
        Assert.Null(after.DragAreaMissing);
        var effort = Assert.Single(after.Efforts);
        Assert.Equal((Start, Laps, false, 0), (effort.Start.UtcDateTime, effort.Laps, effort.Drafting, effort.OtherRiders));
        Assert.Equal(12.5, effort.Speed, 6);
        Assert.Equal(300, effort.Power, 6);
        Assert.InRange(effort.AirDensity!.Value, 1.21, 1.23); // between the hours either side
        Assert.True(effort.AirDensityEstimated);
        // 300 W × 0.98 less about 26 W of rolling, over ½ρv³ a little reduced by leaning in the bends.
        Assert.InRange(effort.DragArea!.Value, 0.225, 0.24);
        Assert.Equal(Math.Round(effort.DragArea.Value, 3), effort.DragArea.Value);

        var seen = (await coach.GetFromJsonAsync<SessionSteadyEffortsDTO>(Coached(session)))!;
        Assert.Null(seen.TotalMass);
        Assert.Null(seen.DragAreaMissing);
        // Worked out with 90 kg: a coach gets the same whatever the weight is within the 10 kg step.
        Assert.InRange(Assert.Single(seen.Efforts).DragArea!.Value, effort.DragArea.Value * 0.985, effort.DragArea.Value - 0.001);
        var coached = await coach.GetStringAsync(Coached(session));
        foreach (var kilograms in new[] { 86.5, 94.9 })
        {
            await SaveAsync(client, session, kilograms);
            Assert.Equal(coached, await coach.GetStringAsync(Coached(session)));
        }
        await SaveAsync(client, session, 95);
        Assert.NotEqual(coached, await coach.GetStringAsync(Coached(session)));
        using var stranger = Client(Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(Coached(session))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(Own(session))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(coach, session, 70)).StatusCode);
    }

    [Fact]
    public async Task The_weight_counts_from_its_session_until_the_next_one_and_can_be_removed()
    {
        var first = await SeedAsync(Start.AddDays(-14));
        var second = await SeedAsync(Start.AddDays(-7));
        var third = await SeedAsync();
        using var client = Client(rider.ToString());

        await SaveAsync(client, second, 80);
        Assert.Equal([80, 80, 80], await MassesAsync()); // the first one entered also counts for earlier sessions
        await SaveAsync(client, third, 90);
        await SaveAsync(client, second, 82); // corrected
        Assert.Equal([82, 82, 90], await MassesAsync());

        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(client, third, 12)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(client, third, 900)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SaveAsync(client, third, null)).StatusCode);
        Assert.Equal([null, null, null], await MassesAsync());

        async Task<double?[]> MassesAsync() =>
            [(await ReadAsync(client, first)).TotalMass, (await ReadAsync(client, second)).TotalMass, (await ReadAsync(client, third)).TotalMass];
    }

    [Fact]
    public async Task Laps_behind_somebody_are_marked_and_nothing_tells_who_it_was()
    {
        var other = Guid.NewGuid();
        // Somebody 2 s ahead from half way, a third rider half a lap away all the time, and the rider's own second transponder.
        var session = await SeedAsync(ahead: other);
        using var client = Client(rider.ToString());
        await SaveAsync(client, session, 85);

        var json = await client.GetStringAsync(Own(session));
        var efforts = (await ReadAsync(client, session)).Efforts;

        Assert.Equal([false, true], efforts.Select(e => e.Drafting));
        Assert.Equal([12, 12], efforts.Select(e => e.Laps));
        Assert.Equal([2, 2], efforts.Select(e => e.OtherRiders)); // the one ahead crosses the last line of the first half
        Assert.DoesNotContain(other.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ransponder", json);
    }

    [Fact]
    public async Task Outdoors_without_density_and_with_a_derny_there_is_a_reason_and_no_figure()
    {
        using var client = Client(rider.ToString());
        var outdoor = await SeedAsync(environment: "Outdoor");
        await SaveAsync(client, outdoor, 85);
        var windy = await ReadAsync(client, outdoor);
        Assert.Equal(DragAreaMissingReasons.Outdoor, windy.DragAreaMissing);
        Assert.Null(Assert.Single(windy.Efforts).DragArea);

        var unknown = await ReadAsync(client, await SeedAsync(Start.AddDays(-7), environment: null));
        Assert.Equal(DragAreaMissingReasons.AirDensity, unknown.DragAreaMissing);
        Assert.Null(Assert.Single(unknown.Efforts).DragArea);

        var paced = await ReadAsync(client, await SeedAsync(Start.AddDays(-14), derny: true));
        Assert.Empty(paced.Efforts);
        Assert.Equal(NoSteadyEffortReasons.Derny, paced.NoneReason);

        // A derny session an admin entered by hand counts the same; a race does not make it one.
        var entered = await ReadAsync(client, await SeedAsync(Start.AddDays(-21), period: LeaderboardExclusionKind.Derny));
        Assert.Empty(entered.Efforts);
        Assert.Equal(NoSteadyEffortReasons.Derny, entered.NoneReason);
        Assert.Single((await ReadAsync(client, await SeedAsync(Start.AddDays(-28), period: LeaderboardExclusionKind.Race))).Efforts);
    }

    [Fact]
    public async Task An_hour_without_density_leaves_out_its_own_efforts_and_an_estimate_in_the_next_hour_shows()
    {
        using var client = Client(rider.ToString());
        // 18:56 to 19:04 with somebody just ahead from 19:00: two efforts, and a density at 20:00 only reaches the second.
        var session = await SeedAsync(Start.AddMinutes(26), ahead: Guid.NewGuid(), environment: null);
        await SaveAsync(client, session, 85);
        await AddHourAsync(20, estimated: true);
        var partly = await ReadAsync(client, session);
        Assert.Null(partly.DragAreaMissing);
        Assert.Equal([false, true], partly.Efforts.Select(e => e.DragArea is not null));
        Assert.Equal([false, true], partly.Efforts.Select(e => e.AirDensityEstimated));

        // The first one lies between a measured 18:00 and an estimated 19:00.
        await AddHourAsync(18, estimated: false);
        await AddHourAsync(19, estimated: true);
        Assert.All((await ReadAsync(client, session)).Efforts, e => Assert.True(e is { DragArea: not null, AirDensityEstimated: true }));

        async Task AddHourAsync(int hour, bool estimated)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(new FacilityConditionsHour
            {
                FacilityId = facility, HourStart = Start.Date.AddHours(hour), Environment = "Indoor", AirDensity = 1.2,
                AirDensityEstimated = estimated, SyncedAtUtc = Start
            });
            await storage.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Without_power_there_is_nothing_to_say()
    {
        using var client = Client(rider.ToString());
        foreach (var session in new[] { await SeedAsync(power: null), await SeedAsync(Start.AddDays(-7), recording: false) })
        {
            var none = await ReadAsync(client, session);
            Assert.Empty(none.Efforts);
            Assert.Equal((null, null), (none.NoneReason, none.DragAreaMissing));
        }
    }

    [Fact]
    public async Task Deleting_the_profile_deletes_the_weight()
    {
        var session = await SeedAsync();
        using var client = Client(rider.ToString());
        await SaveAsync(client, session, 85);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(new StatsProfile { UserId = rider, ProfileName = "Rider" });
            await storage.SaveChangesAsync();
        }
        using var admin = Client(Guid.NewGuid().ToString(), "statistics.definitions.manage|platform|");

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/statistics/profiles/{rider}")).StatusCode);

        await using var check = factory.Services.CreateAsyncScope();
        Assert.False(await check.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<RiderTotalMass>().AnyAsync(m => m.UserId == rider));
    }

    private static string Own(Guid session) => $"/api/statistics/me/sessions/{session}/steady-efforts";
    private string Coached(Guid session) => $"/api/statistics/riders/{rider}/riding-sessions/{session}/steady-efforts";

    private static async Task<SessionSteadyEffortsDTO> ReadAsync(HttpClient client, Guid session) =>
        (await client.GetFromJsonAsync<SessionSteadyEffortsDTO>(Own(session)))!;

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Guid session, double? kilograms) =>
        client.PutAsJsonAsync($"/api/statistics/me/sessions/{session}/total-mass", new SaveTotalMassRequest(kilograms));

    /// <summary>Laps of 250 m in 20 s over two loops with a 1 Hz recording at a steady 300 W.</summary>
    private async Task<Guid> SeedAsync(DateTime? start = null, Guid? ahead = null, string? environment = "Indoor", bool derny = false,
        int? power = 300, bool recording = true, LeaderboardExclusionKind? period = null)
    {
        var begin = start ?? Start;
        var (transponder, second) = (Guid.NewGuid(), Guid.NewGuid());
        Guid[] loops = [Guid.NewGuid(), Guid.NewGuid()], points = [Guid.NewGuid(), Guid.NewGuid()];
        var passings = Enumerable.Range(0, Laps * 2 + 1).Select(i => new PassingFact
        {
            PassingId = Guid.NewGuid(), TransponderId = transponder, TimingPointId = loops[i % 2], Time = begin.AddSeconds(i * LapSeconds / 2)
        }).ToList();
        var end = passings[^1].Time;
        RidingSession Session(Guid of) => new()
        {
            Id = Guid.NewGuid(), TransponderId = of, FacilityId = facility, StartPassingId = passings[0].PassingId, EndPassingId = passings[^1].PassingId,
            TimeStart = begin, TimeEnd = end, PassingCount = passings.Count, SampleCount = passings.Count - 1, DistanceMetres = Laps * 250,
            MovingTime = end - begin, MaxSpeed = 12.5, ValidEntryCount = 1, StatsProfileUserId = rider
        };
        IEnumerable<PassingFact> Follow(Guid of, double seconds, DateTime from) => passings.Where(p => p.Time >= from).Select(p => new PassingFact
        {
            PassingId = Guid.NewGuid(), TransponderId = of, TimingPointId = p.TimingPointId, Time = p.Time.AddSeconds(seconds)
        });
        var session = Session(transponder);
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.Add(session);
        storage.AddRange(passings);
        storage.AddRange(passings.Zip(passings.Skip(1)).Select((p, i) => new Sample
        {
            Id = Guid.NewGuid(), StartPassingId = p.First.PassingId, EndPassingId = p.Second.PassingId, SessionId = session.Id, TransponderId = transponder,
            CoursePointStartId = points[i % 2], CoursePointEndId = points[(i + 1) % 2], TimeStart = p.First.Time, TimeEnd = p.Second.Time,
            Duration = p.Second.Time - p.First.Time, Distance = 125, Speed = 12.5, ClosedLoopDistanceMetres = 250
        }));
        if (ahead is { } other)
        {
            storage.Add(Session(second));
            storage.AddRange(Follow(second, -0.05, begin));
            storage.AddRange(Follow(other, -2, begin.AddSeconds(Laps / 2 * LapSeconds)));
            storage.AddRange(Follow(Guid.NewGuid(), LapSeconds / 4, begin));
        }
        if (environment is not null)
            storage.AddRange(new[] { 0, 1 }.Select(hour => new FacilityConditionsHour
            {
                FacilityId = facility, HourStart = begin.AddMinutes(-30).AddHours(hour), Environment = environment, AirDensity = 1.20 + hour * 0.03,
                AirDensityEstimated = true, SyncedAtUtc = begin
            }));
        if (period is { } kind) storage.Add(new LeaderboardExclusion
        {
            Id = Guid.NewGuid(), FacilityId = facility, Kind = kind, Reason = "Entered by hand", StartsAtUtc = begin.AddMinutes(-5), EndsAtUtc = end.AddMinutes(5),
            CreatedAtUtc = begin, UpdatedAtUtc = begin
        });
        if (derny) storage.Add(new DernyPresence { TransponderId = Guid.NewGuid(), FacilityId = facility, TimeStart = begin.AddMinutes(-5), TimeEnd = end });
        if (recording)
        {
            var device = new DeviceRecording
            {
                Id = Guid.NewGuid(), UserId = rider, TimeStart = begin.AddSeconds(-90), TimeEnd = end.AddSeconds(90), UploadedAt = end,
                ContentHash = Guid.NewGuid().ToString("N")
            };
            // Any clock offset fits laps this even, so the recording covers the whole offset search either side.
            device.Data = DeviceRecordingData.From(device.Id, Enumerable.Range(-90, (int)(end - begin).TotalSeconds + 180)
                .Select(s => new DeviceRecord(begin.AddSeconds(s), 1200 + s * 12.5, null, null, power, 95)).ToList());
            storage.Add(device);
        }
        await storage.SaveChangesAsync();
        return session.Id;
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

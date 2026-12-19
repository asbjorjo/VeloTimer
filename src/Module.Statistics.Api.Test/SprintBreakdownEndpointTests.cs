using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Sprint breakdown on rider and coach session entries (docs/sprint-breakdown-plan.md), on Sola's loops.</summary>
public sealed class SprintBreakdownEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private static readonly DateTime T0 = new(2026, 12, 18, 18, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Rider = Guid.Parse("7d0c5a2a-3e4f-4a71-8cbd-2e3f4a5b6c7d");
    private static readonly Guid Finish = Guid.NewGuid(), Line200 = Guid.NewGuid(), Green = Guid.NewGuid(), Line100 = Guid.NewGuid(), Red = Guid.NewGuid();

    /// <summary>Whole ticks, so sums of passing times compare exactly.</summary>
    private static DateTime At(double seconds) => T0.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Entries_CarryLeadInEntrySegmentsAndDropOff_ForSwitchedOnConfigurationsOnly()
    {
        var (session, full, missed, plain) = await SeedAsync();

        foreach (var root in new[] { "/api/statistics/me/sessions", $"/api/statistics/riders/{Rider}/riding-sessions" })
        {
            using var client = root.StartsWith("/api/statistics/me") ? RiderClient() : CoachClient();
            var entries = (await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"{root}/{session.Id}/entries"))!;

            var breakdown = entries.Single(entry => entry.Id == full.Id).Breakdown!;
            // Lead-in: the finish-to-finish lap before the entry segment, 250 m in 20 s.
            Assert.Equal((Finish, Finish, 250d, TimeSpan.FromSeconds(20)),
                (breakdown.LeadIn!.FromCoursePointId, breakdown.LeadIn.ToCoursePointId, breakdown.LeadIn.DistanceMetres, breakdown.LeadIn.Duration));
            Assert.Equal((Finish, Line200, 50d, TimeSpan.FromSeconds(3.5)),
                (breakdown.Entry!.FromCoursePointId, breakdown.Entry.ToCoursePointId, breakdown.Entry.DistanceMetres, breakdown.Entry.Duration));
            Assert.Equal(50 / 3.5, breakdown.Entry.Speed, 6);
            Assert.Equal([(Line200, Green), (Green, Line100), (Line100, Red), (Red, Finish)],
                breakdown.Segments.Select(segment => (segment.FromCoursePointId, segment.ToCoursePointId)));
            Assert.Equal((Line200, Line100, 100d, TimeSpan.FromSeconds(6.7)),
                (breakdown.FirstPart!.FromCoursePointId, breakdown.FirstPart.ToCoursePointId, breakdown.FirstPart.DistanceMetres, breakdown.FirstPart.Duration));
            Assert.Equal((Line100, Finish, 100d, TimeSpan.FromSeconds(6.9)),
                (breakdown.FinalPart!.FromCoursePointId, breakdown.FinalPart.ToCoursePointId, breakdown.FinalPart.DistanceMetres, breakdown.FinalPart.Duration));
            Assert.Equal(1 - 6.7 / 6.9, breakdown.DropOff!.Value, 6);
            Assert.Equal(TimeSpan.FromSeconds(0.2), breakdown.DropOffTime);

            // A missed 100 m passing leaves no drop-off; the effort right after a stop has no entry or lead-in.
            var gap = entries.Single(entry => entry.Id == missed.Id).Breakdown!;
            Assert.Null(gap.LeadIn);
            Assert.Null(gap.Entry);
            Assert.Equal(3, gap.Segments.Count);
            Assert.Null(gap.FirstPart);
            Assert.Null(gap.DropOff);

            Assert.Null(entries.Single(entry => entry.Id == plain.Id).Breakdown);
        }
    }

    [Fact]
    public async Task Entries_KeepBreakdownAndIntermediatesWhenOtherItemsFillTheSession()
    {
        var (session, full, _, plain) = await SeedAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // More results of the plain configuration than the read cap, all ending before the sprint.
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var seeded = await storage.Set<StatisticsEntry>().Include(e => e.StatisticsItem).Include(e => e.StatisticsItemConfig)
                .Include(e => e.StatsProfile).Include(e => e.Facility).SingleAsync(e => e.Id == plain.Id);
            storage.AddRange(Enumerable.Range(0, 600).Select(i => new StatisticsEntry
            {
                Id = Guid.NewGuid(), StatisticsItem = seeded.StatisticsItem, StatisticsItemConfig = seeded.StatisticsItemConfig,
                StatsProfile = seeded.StatsProfile, TransponderId = seeded.TransponderId, Facility = seeded.Facility, SessionId = session.Id,
                TimeStart = At(-1000 + i), TimeEnd = At(-999 + i), Duration = TimeSpan.FromSeconds(1), Speed = 200, DistanceMetres = 200
            }));
            await storage.SaveChangesAsync();
            // Write the sprint again, so it is read after the others when no order is asked for.
            var sprint = await storage.Set<StatisticsEntry>().SingleAsync(e => e.Id == full.Id);
            storage.Remove(sprint);
            await storage.SaveChangesAsync();
            storage.Add(new StatisticsEntry
            {
                Id = sprint.Id, StatisticsItemKey = sprint.StatisticsItemKey, StatisticsItemConfigKey = sprint.StatisticsItemConfigKey,
                StatsProfileUserId = sprint.StatsProfileUserId, TransponderId = sprint.TransponderId, FacilityKey = sprint.FacilityKey,
                SessionId = sprint.SessionId, TimeStart = sprint.TimeStart, TimeEnd = sprint.TimeEnd, Duration = sprint.Duration,
                Speed = sprint.Speed, DistanceMetres = sprint.DistanceMetres, IsValid = sprint.IsValid
            });
            await storage.SaveChangesAsync();
        }

        using var client = RiderClient();
        var entry = (await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"/api/statistics/me/sessions/{session.Id}/entries"))!
            .Single(e => e.Id == full.Id);
        Assert.NotNull(entry.Breakdown);
        Assert.NotEmpty(entry.Intermediates);
    }

    [Fact]
    public void Merge_JoinsOverlappingTouchingAndNestedWindows()
    {
        (DateTime, DateTime) W(double from, double to) => (At(from), At(to));
        Assert.Equal([W(0, 30), W(40, 50)],
            Endpoints.SprintBreakdown.Merge([W(40, 50), W(0, 20), W(5, 10), W(20, 30)]));
        Assert.Equal([W(0, 60)], Endpoints.SprintBreakdown.Merge([W(0, 60), W(10, 20), W(30, 40)]));
        Assert.Empty(Endpoints.SprintBreakdown.Merge([]));
    }

    [Fact]
    public async Task LeadIn_IsLeftOutWhenSlowerThanTwiceTheEffortThreshold()
    {
        var (session, full, _, _) = await SeedAsync();
        using var client = RiderClient();

        // The 20 s lead-in lap is within twice the 13.6 s effort.
        var entries = (await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"/api/statistics/me/sessions/{session.Id}/entries"))!;
        Assert.NotNull(entries.Single(entry => entry.Id == full.Id).Breakdown!.LeadIn);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Slow the lead-in lap down to 30 s: more than twice the effort's 13.6 s.
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var first = await storage.Set<Sample>().SingleAsync(sample => sample.SessionId == session.Id && sample.TimeStart == At(0));
            first.TimeStart = At(-10);
            first.Duration = At(4) - At(-10);
            await storage.SaveChangesAsync();
        }
        var slow = (await client.GetFromJsonAsync<List<RiderSessionEntryDTO>>($"/api/statistics/me/sessions/{session.Id}/entries"))!
            .Single(entry => entry.Id == full.Id).Breakdown!;
        Assert.Null(slow.LeadIn);
        Assert.NotNull(slow.Entry);
        Assert.Equal(1 - 6.7 / 6.9, slow.DropOff!.Value, 6);
    }

    [Fact]
    public async Task DropOffTrend_GivesMedianFastestAndEntrySpeedPerSession()
    {
        var (session, full, _, _) = await SeedAsync();

        foreach (var root in new[] { "/api/statistics/me", $"/api/statistics/riders/{Rider}" })
        {
            using var client = root.EndsWith("/me") ? RiderClient() : CoachClient();
            var trend = (await client.GetFromJsonAsync<RiderDropOffTrendDTO>($"{root}/items/{full.StatisticsItem.Id}/drop-off?limit=10"))!;

            Assert.Equal(full.StatisticsItem.Id, trend.StatisticsItemId);
            Assert.Equal(trend.Sessions.OrderBy(point => point.TimeStart).Select(point => point.SessionId), trend.Sessions.Select(point => point.SessionId));
            var point = trend.Sessions.Single(p => p.SessionId == session.Id);
            // Only the full effort has a drop-off; the fastest effort (13.5 s) missed its 100 m passing.
            Assert.Equal(1, point.Efforts);
            Assert.Equal(1 - 6.7 / 6.9, point.MedianDropOff!.Value, 6);
            Assert.Null(point.FastestDropOff);
            Assert.Equal(TimeSpan.FromSeconds(13.5), point.FastestDuration);
            Assert.Equal(50 / 3.5, point.MedianEntrySpeed!.Value, 6);

            using var bad = await client.GetAsync($"{root}/items/{full.StatisticsItem.Id}/drop-off?limit=0");
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, bad.StatusCode);
            using var badThreshold = await client.GetAsync($"{root}/items/{full.StatisticsItem.Id}/drop-off?maxSeconds=0");
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, badThreshold.StatusCode);
            using var badRange = await client.GetAsync($"{root}/items/{full.StatisticsItem.Id}/drop-off?from=2026-12-02T00:00:00Z&to=2026-12-01T00:00:00Z");
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, badRange.StatusCode);

            // from/to keep only sessions that overlap the range.
            var start = new DateTimeOffset(DateTime.SpecifyKind(session.TimeStart, DateTimeKind.Utc));
            string Utc(DateTimeOffset instant) => Uri.EscapeDataString(instant.ToString("O"));
            Assert.Contains((await client.GetFromJsonAsync<RiderDropOffTrendDTO>(
                $"{root}/items/{full.StatisticsItem.Id}/drop-off?from={Utc(start.AddDays(-1))}&to={Utc(start.AddDays(1))}"))!.Sessions, p => p.SessionId == session.Id);
            Assert.DoesNotContain((await client.GetFromJsonAsync<RiderDropOffTrendDTO>(
                $"{root}/items/{full.StatisticsItem.Id}/drop-off?to={Utc(start)}"))!.Sessions, p => p.SessionId == session.Id);

            // A threshold of 13.55 s keeps the 13.5 s effort only: it becomes the session's one effort, without a drop-off.
            var sprints = (await client.GetFromJsonAsync<RiderDropOffTrendDTO>(
                $"{root}/items/{full.StatisticsItem.Id}/drop-off?maxSeconds=13.55"))!.Sessions.Single(p => p.SessionId == session.Id);
            Assert.Equal((0, (double?)null, TimeSpan.FromSeconds(13.5)), (sprints.Efforts, sprints.MedianDropOff, sprints.FastestDuration));
            // Below every effort the session drops out.
            Assert.DoesNotContain((await client.GetFromJsonAsync<RiderDropOffTrendDTO>(
                $"{root}/items/{full.StatisticsItem.Id}/drop-off?maxSeconds=10"))!.Sessions, p => p.SessionId == session.Id);
        }

        using var stranger = factory.CreateClient();
        stranger.DefaultRequestHeaders.Add("X-Test-Subject", "9fce7242-5061-4293-adef-4a5b6c7d8e9f");
        using var forbidden = await stranger.GetAsync($"/api/statistics/riders/{Rider}/items/{full.StatisticsItem.Id}/drop-off");
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task DropOffTrend_KeepsOlderSessionsWhenANewerOneHasManyResults()
    {
        var (session, full, _, _) = await SeedAsync();
        // A later session with more results than the whole breakdown budget, all without samples.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var seeded = await storage.Set<StatisticsEntry>().Include(e => e.StatisticsItem).Include(e => e.StatisticsItemConfig)
                .Include(e => e.StatsProfile).Include(e => e.Facility).SingleAsync(e => e.Id == full.Id);
            var busy = new RidingSession
            {
                Id = Guid.NewGuid(), TransponderId = seeded.TransponderId, FacilityId = seeded.Facility.Id, StartPassingId = Guid.NewGuid(),
                EndPassingId = Guid.NewGuid(), TimeStart = T0.AddDays(1), TimeEnd = T0.AddDays(1).AddHours(4), PassingCount = 3000,
                SampleCount = 2999, DistanceMetres = 150000, MovingTime = TimeSpan.FromHours(4), MaxSpeed = 17, ValidEntryCount = 600,
                StatsProfileUserId = Rider
            };
            storage.Add(busy);
            storage.AddRange(Enumerable.Range(0, 600).Select(i => new StatisticsEntry
            {
                Id = Guid.NewGuid(), StatisticsItem = seeded.StatisticsItem, StatisticsItemConfig = seeded.StatisticsItemConfig,
                StatsProfile = seeded.StatsProfile, TransponderId = seeded.TransponderId, Facility = seeded.Facility, SessionId = busy.Id,
                TimeStart = busy.TimeStart.AddSeconds(20 * i), TimeEnd = busy.TimeStart.AddSeconds(20 * i + 14), Duration = TimeSpan.FromSeconds(14),
                Speed = 200 / 14.0, DistanceMetres = 200
            }));
            await storage.SaveChangesAsync();
        }

        using var client = RiderClient();
        var trend = (await client.GetFromJsonAsync<RiderDropOffTrendDTO>($"/api/statistics/me/items/{full.StatisticsItem.Id}/drop-off?limit=30"))!;

        var older = trend.Sessions.Single(p => p.SessionId == session.Id);
        Assert.Equal(1, older.Efforts);
        Assert.Equal(1 - 6.7 / 6.9, older.MedianDropOff!.Value, 6);
        Assert.Equal(TimeSpan.FromSeconds(13.5), older.FastestDuration);
    }

    private async Task<(RidingSession Session, StatisticsEntry Full, StatisticsEntry Missed, StatisticsEntry Plain)> SeedAsync()
    {
        var item = new StatisticsItem { Id = Guid.NewGuid(), Name = "200m", Distance = 200 };
        var config = new SimpleStatisticsItemConfig
        {
            Id = Guid.NewGuid(), StatisticsItem = item, CoursePointStart = Line200, CoursePointEnd = Finish,
            IntermediateCoursePointIds = [Green, Line100], SprintBreakdown = true
        };
        var plainConfig = new SimpleStatisticsItemConfig { Id = Guid.NewGuid(), StatisticsItem = item, CoursePointStart = Green, CoursePointEnd = Finish };
        var facility = new StatisticsFacility { Id = Guid.NewGuid() };
        var profile = new StatsProfile { UserId = Rider, ProfileName = "Sprinter", IsPublic = false };
        var session = new RidingSession
        {
            Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = facility.Id, StartPassingId = Guid.NewGuid(),
            EndPassingId = Guid.NewGuid(), TimeStart = T0, TimeEnd = T0.AddMinutes(10), PassingCount = 20, SampleCount = 19,
            DistanceMetres = 1000, MovingTime = TimeSpan.FromMinutes(2), MaxSpeed = 16, ValidEntryCount = 3, StatsProfileUserId = Rider
        };
        StatisticsEntry Entry(StatisticsItemConfig with, double start, double end) => new()
        {
            Id = Guid.NewGuid(), StatisticsItem = item, StatisticsItemConfig = with, StatsProfile = profile,
            TransponderId = session.TransponderId, Facility = facility, SessionId = session.Id,
            TimeStart = At(start), TimeEnd = At(end), Duration = At(end) - At(start),
            Speed = 200 / (end - start), DistanceMetres = 200
        };
        var full = Entry(config, 23.5, 37.1);
        var missed = Entry(config, 300, 313.5);
        var plain = Entry(plainConfig, 27.5, 37.1);

        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.Add(session);
        storage.AddRange(full, missed, plain);
        await storage.SaveChangesAsync();

        Sample Sample(Guid from, Guid to, double start, double end, double metres) => new()
        {
            Id = Guid.NewGuid(), StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(), SessionId = session.Id,
            TransponderId = session.TransponderId, FacilityKey = facility.Key, CoursePointStartId = from, CoursePointEndId = to,
            TimeStart = At(start), TimeEnd = At(end), Duration = At(end) - At(start),
            Distance = metres, Speed = metres / (end - start), ClosedLoopDistanceMetres = 250
        };
        storage.AddRange(
            // Lead-in lap, Finish to Finish.
            Sample(Finish, Line200, 0, 4, 50), Sample(Line200, Green, 4, 8.8, 60), Sample(Green, Line100, 8.8, 12, 40),
            Sample(Line100, Red, 12, 18.8, 85), Sample(Red, Finish, 18.8, 20, 15),
            // Entry segment, then the 200 m.
            Sample(Finish, Line200, 20, 23.5, 50),
            Sample(Line200, Green, 23.5, 27.5, 60), Sample(Green, Line100, 27.5, 30.2, 40),
            Sample(Line100, Red, 30.2, 36, 85), Sample(Red, Finish, 36, 37.1, 15),
            // A stop on the infield, then a 200 m whose 100 m passing was missed.
            Sample(Finish, Line200, 37.1, 300, 50),
            Sample(Line200, Green, 300, 304, 60), Sample(Green, Red, 304, 312.4, 125), Sample(Red, Finish, 312.4, 313.5, 15));
        await storage.SaveChangesAsync();
        return (session, full, missed, plain);
    }

    private HttpClient RiderClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", Rider.ToString());
        return client;
    }

    private HttpClient CoachClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", "8ebd6131-4f50-4182-9cde-3f4a5b6c7d8e");
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"rider.view|rider|{Rider:D}");
        return client;
    }
}

using System.Net;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Api.Live;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>The public facility live stream (docs/live-rider-feed-plan.md "Facility stream", issue #251).</summary>
public sealed class FacilityLiveEndpointTests : IAsyncLifetime, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Guid Facility = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Elsewhere = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private const short FacilityKey = 1;
    private const short ElsewhereKey = 2;
    private const string Route = "/api/statistics/public/facilities/10000000-0000-0000-0000-000000000001/live";

    private readonly DateTime now = DateTime.UtcNow;
    private readonly StatisticsItem lap = new() { Id = Guid.NewGuid(), Name = "Lap", Distance = 250 };
    private readonly SimpleStatisticsItemConfig config;
    private readonly StatsProfile anna = Profile("Anna", isPublic: true);
    private readonly StatsProfile secret = Profile("Secret", isPublic: false);
    // Long unless a test needs the periodic read, so reads follow the test's own hints.
    private TimeSpan refresh = TimeSpan.FromMinutes(1);
    private int maxPerAddress = 10;
    private TimeSpan readDelay = TimeSpan.Zero;
    private readonly StatisticsApiFactory factory;
    private readonly CancellationTokenSource cancel = new(TimeSpan.FromSeconds(30));
    private RidingSession riding = null!;
    private Sample split = null!;

    public FacilityLiveEndpointTests()
    {
        config = new() { Id = Guid.NewGuid(), StatisticsItem = lap, CoursePointStart = Guid.NewGuid(), CoursePointEnd = Guid.NewGuid() };
        factory = new()
        {
            ConfigureAdditionalServices = services => services.Configure<RiderLiveOptions>(options =>
            {
                options.HeartbeatInterval = TimeSpan.FromSeconds(1);
                options.FacilityReadDelay = readDelay;
                options.FacilityRefreshInterval = refresh;
                options.MaxFacilityStreamsPerAddress = maxPerAddress;
            })
        };
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        cancel.Dispose();
        factory.Dispose();
    }

    private async Task SeedAsync()
    {
        await factory.InitializeDatabaseAsync();
        await SaveAsync(new StatisticsFacility { Key = FacilityKey, Id = Facility }, new StatisticsFacility { Key = ElsewhereKey, Id = Elsewhere });
        riding = Session(anna, now.AddMinutes(-20), now.AddSeconds(-10));
        var hidden = Session(secret, now.AddMinutes(-20), now.AddSeconds(-10));
        var unowned = Session(null, now.AddMinutes(-20), now.AddSeconds(-10));
        var gone = Profile("Gone home", isPublic: true);
        var away = Profile("Elsewhere", isPublic: true);
        var rested = Session(gone, now.AddMinutes(-20), now.AddMinutes(-5));
        var other = Session(away, now.AddMinutes(-20), now.AddSeconds(-10), Elsewhere);
        split = Sample(riding, now.AddSeconds(-10), 5);
        await SaveAsync(anna, secret, gone, away, riding, hidden, unowned, rested, other, split,
            Sample(riding, now.AddMinutes(-10), 20), Sample(hidden, now.AddSeconds(-10), 7), Sample(unowned, now.AddSeconds(-10), 8),
            Sample(rested, now.AddMinutes(-5), 9), Sample(other, now.AddSeconds(-10), 6),
            Entry(riding, anna, now.AddSeconds(-10), 21), Entry(riding, anna, now.AddSeconds(-9), 3, valid: false),
            // The transponder changed hands mid-session: another rider's result never shows under Anna's name.
            Entry(riding, secret, now.AddSeconds(-11), 22));
    }

    [Fact]
    public async Task SnapshotHoldsOnlyPublicRidersOnTrackHere()
    {
        await SeedAsync();
        await using var stream = await OpenAsync();
        var item = await stream.NextDataAsync(FacilityLiveEvents.Snapshot);
        var snapshot = Parse<FacilityLiveSnapshotDTO>(item);

        Assert.Equal(Facility, snapshot.FacilityId);
        Assert.Equal((riding.Id, "Anna"), Assert.Single(snapshot.Riders.Select(r => (r.SessionId, r.ProfileName))));
        var sample = Assert.Single(snapshot.Samples); // the ten minutes old one is outside the window
        Assert.Equal((split.Id, riding.Id, split.CoursePointEndId, split.CourseLayoutId),
            (sample.Id, sample.SessionId, sample.CoursePointEndId, sample.CourseLayoutId));
        Assert.Equal(TimeSpan.Zero, sample.TimeEnd.Offset);
        var entry = Assert.Single(snapshot.Entries);
        Assert.Equal((TimeSpan.FromSeconds(21), "Lap", lap.Id), (entry.Duration, entry.ItemName, entry.StatisticsItemId));
        Assert.DoesNotContain(anna.UserId.ToString(), item.Data); // riders are known by session, not account
        Assert.Equal(FacilityLiveEvents.Heartbeat, (await stream.NextAsync(null)).EventType);
    }

    [Fact]
    public async Task HintsSendNewRowsRidersRevisionsAndDepartures()
    {
        await SeedAsync();
        await factory.LiveHints.Subscribed.WaitAsync(TimeSpan.FromSeconds(10));
        await using var stream = await OpenAsync();
        await stream.NextDataAsync(FacilityLiveEvents.Snapshot);

        // A new split and a new rider.
        var next = Sample(riding, DateTime.UtcNow, 5);
        var bob = Profile("Bob", isPublic: true);
        var second = Session(bob, DateTime.UtcNow, DateTime.UtcNow);
        await SaveAsync(next, bob, second);
        await HintAsync();
        Assert.Equal(new { SessionId = second.Id, ProfileName = "Bob" }, Named(await stream.NextDataAsync(FacilityLiveEvents.Rider)));
        Assert.Equal(next.Id, Parse<FacilityLiveSampleDTO>(await stream.NextDataAsync(FacilityLiveEvents.Sample)).Id);

        // A late passing rebuilt the split.
        await ChangeAsync(storage => storage.Remove(storage.Set<Sample>().Single(s => s.Id == next.Id)));
        await HintAsync();
        var revised = Parse<FacilityLiveRevisedDTO>(await stream.NextDataAsync(FacilityLiveEvents.Revised));
        Assert.Equal(next.Id, Assert.Single(revised.RemovedSampleIds));
        Assert.Empty(revised.RemovedEntryIds);

        // Anna makes her profile private: she is gone from the next read.
        await ChangeAsync(storage => storage.Set<StatsProfile>().Single(p => p.UserId == anna.UserId).IsPublic = false);
        await HintAsync();
        Assert.Equal(riding.Id, Parse<FacilityLiveRiderLeftDTO>(await stream.NextDataAsync(FacilityLiveEvents.Left)).SessionId);

        // A hint from an older processor names no facility and still wakes the feed; one for another facility does not.
        await SaveAsync(Sample(second, DateTime.UtcNow, 4));
        await factory.LiveHints.PublishAsync([new RiderLiveHint(bob.UserId, now, Elsewhere)], CancellationToken.None);
        Assert.Equal(FacilityLiveEvents.Heartbeat, (await stream.NextAsync(null)).EventType);
        await factory.LiveHints.PublishAsync([new RiderLiveHint(bob.UserId, now)], CancellationToken.None);
        Assert.Equal(second.Id, Parse<FacilityLiveSampleDTO>(await stream.NextDataAsync(FacilityLiveEvents.Sample)).SessionId);
    }

    [Fact]
    public async Task RidersCarryTheLapsOfTheirSessionAndEachNewLapSendsThem()
    {
        await SeedAsync();
        var round = new StatisticsItem { Id = Guid.NewGuid(), Name = "Runde", DistanceMode = StatisticsDistanceMode.CourseLayout };
        var here = new SimpleStatisticsItemConfig
        {
            Id = Guid.NewGuid(), StatisticsItem = round, CoursePointStart = TestFacilityCourses.LapLine, CoursePointEnd = TestFacilityCourses.LapLine
        };
        var elsewhere = Session(anna, now.AddHours(-3), now.AddHours(-2));
        var bob = Profile("Bob", isPublic: true);
        var lent = Session(bob, now.AddMinutes(-15), now.AddSeconds(-5));
        lent.OwnedUntil = now.AddSeconds(-60);
        await SaveAsync(round, here, elsewhere, bob, lent);
        await SaveAsync(Lap(riding, anna, now.AddMinutes(-15)), Lap(riding, anna, now.AddMinutes(-14)), Lap(riding, anna, now.AddSeconds(-20)),
            Lap(riding, anna, now.AddSeconds(-50), valid: false), Lap(riding, secret, now.AddSeconds(-40)), Lap(elsewhere, anna, now.AddHours(-2)),
            Lap(lent, bob, now.AddSeconds(-90)), Lap(lent, bob, now.AddSeconds(-30)));
        await factory.LiveHints.Subscribed.WaitAsync(TimeSpan.FromSeconds(10));
        await using var stream = await OpenAsync();
        var snapshot = Parse<FacilityLiveSnapshotDTO>(await stream.NextDataAsync(FacilityLiveEvents.Snapshot));
        // This session only, valid, and her own; Bob's lap after he gave the transponder away is not his.
        Assert.Equal([("Anna", (int?)3), ("Bob", 1)], snapshot.Riders.Select(rider => (rider.ProfileName, rider.LapCount)));

        var next = Lap(riding, anna, DateTime.UtcNow);
        await SaveAsync(next);
        await HintAsync();
        Assert.Equal((riding.Id, 4), Laps(await stream.NextDataAsync(FacilityLiveEvents.Rider)));
        Assert.Equal(next.Id, Parse<FacilityLiveEntryDTO>(await stream.NextDataAsync(FacilityLiveEvents.Entry)).Id);

        // A moderator rejects it.
        await ChangeAsync(storage =>
        {
            var rejected = storage.Set<StatisticsEntry>().Single(entry => entry.Id == next.Id);
            (rejected.IsValid, rejected.InvalidReason) = (false, StatisticsEntryInvalidReason.BelowMinimumDuration);
        });
        await HintAsync();
        Assert.Equal((riding.Id, 3), Laps(await stream.NextDataAsync(FacilityLiveEvents.Rider)));
        await stream.NextDataAsync(FacilityLiveEvents.Revised);

        static (Guid, int?) Laps(SseItem<string> item) => Parse<FacilityLiveRiderDTO>(item) is var rider ? (rider.SessionId, rider.LapCount) : default;
        StatisticsEntry Lap(RidingSession session, StatsProfile owner, DateTime end, bool valid = true) => new()
        {
            Id = Guid.NewGuid(), StatisticsItemKey = round.Key, StatisticsItemConfigKey = here.Key, StatsProfileUserId = owner.UserId,
            TransponderId = session.TransponderId, FacilityKey = FacilityKey, SessionId = session.Id, TimeStart = end.AddSeconds(-20), TimeEnd = end,
            Duration = TimeSpan.FromSeconds(20), Speed = 12.5, DistanceMetres = 250, IsValid = valid,
            InvalidReason = valid ? null : StatisticsEntryInvalidReason.BelowMinimumDuration
        };
    }

    [Fact]
    public async Task ASessionIsCountedAgainForANewLapButNotForOneThatGotTooOld()
    {
        await SeedAsync();
        var round = new StatisticsItem { Id = Guid.NewGuid(), Name = "Runde", DistanceMode = StatisticsDistanceMode.CourseLayout };
        var here = new SimpleStatisticsItemConfig
        {
            Id = Guid.NewGuid(), StatisticsItem = round, CoursePointStart = TestFacilityCourses.LapLine, CoursePointEnd = TestFacilityCourses.LapLine
        };
        await SaveAsync(round, here);
        var laps = new[] { now.AddSeconds(-100), now.AddSeconds(-50), now }.Select(Lap).ToArray();
        await SaveAsync(laps[0], laps[1]);
        var counts = new FacilityLiveLapCounts();
        Assert.Equal(2, await CountAsync(now.AddSeconds(-120), laps[0], laps[1]));

        // Saved, but not among the laps in the window: only a new count would see it.
        await SaveAsync(laps[2]);
        Assert.Equal(2, await CountAsync(now.AddSeconds(-60), laps[1]));
        Assert.Equal(3, await CountAsync(now.AddSeconds(-60), laps[1], laps[2]));
        // Gone although it is not too old: rejected.
        await ChangeAsync(storage => storage.Remove(storage.Set<StatisticsEntry>().Single(entry => entry.Id == laps[2].Id)));
        Assert.Equal(2, await CountAsync(now.AddSeconds(-60), laps[1]));

        async Task<int> CountAsync(DateTime since, params StatisticsEntry[] recent)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var result = await counts.CountAsync(scope.ServiceProvider.GetRequiredService<StatisticsDbContext>(), round.Id, null,
                [new(riding.Id, anna.UserId, null)], recent.ToLookup(lap => riding.Id, lap => (lap.Id, lap.TimeEnd)), since, CancellationToken.None);
            return result[riding.Id];
        }
        StatisticsEntry Lap(DateTime end) => new()
        {
            Id = Guid.NewGuid(), StatisticsItemKey = round.Key, StatisticsItemConfigKey = here.Key, StatsProfileUserId = anna.UserId,
            TransponderId = riding.TransponderId, FacilityKey = FacilityKey, SessionId = riding.Id, TimeStart = end.AddSeconds(-20), TimeEnd = end,
            Duration = TimeSpan.FromSeconds(20), Speed = 12.5, DistanceMetres = 250, IsValid = true
        };
    }

    [Fact]
    public async Task RidersHaveNoLapCountWhileTheLapIsNotKnown()
    {
        factory.Courses.Failure = new HttpRequestException("down");
        await SeedAsync();
        await using var stream = await OpenAsync();
        Assert.Null(Assert.Single(Parse<FacilityLiveSnapshotDTO>(await stream.NextDataAsync(FacilityLiveEvents.Snapshot)).Riders).LapCount);
    }

    [Fact]
    public async Task RidersDoNotWaitForFacilitiesThatNeverAnswers()
    {
        factory.Courses.NeverAnswers = true;
        await SeedAsync();
        await using var stream = await OpenAsync();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(Assert.Single(Parse<FacilityLiveSnapshotDTO>(await stream.NextDataAsync(FacilityLiveEvents.Snapshot)).Riders).LapCount);
        Assert.True(watch.Elapsed < FacilityLiveFeeds.LapItemWait + TimeSpan.FromSeconds(4), $"The snapshot took {watch.Elapsed}.");
    }

    [Fact]
    public async Task OpeningAFeedReadsOnceUntilTheNextHint()
    {
        readDelay = TimeSpan.FromMilliseconds(500);
        await SeedAsync();
        await using var stream = await OpenAsync();
        await stream.NextDataAsync(FacilityLiveEvents.Snapshot);
        // No hint for this one, so only a needless second read after the delay would send it.
        await SaveAsync(Sample(riding, DateTime.UtcNow, 5));
        Assert.Equal(FacilityLiveEvents.Heartbeat, (await stream.NextAsync(null)).EventType);
    }

    [Fact]
    public async Task ViewersShareTheFeedAndALateOneStartsWithItsCurrentState()
    {
        await SeedAsync();
        await factory.LiveHints.Subscribed.WaitAsync(TimeSpan.FromSeconds(10));
        await using var first = await OpenAsync();
        await first.NextDataAsync(FacilityLiveEvents.Snapshot);
        var next = Sample(riding, DateTime.UtcNow, 5);
        await SaveAsync(next);
        await HintAsync();
        await first.NextDataAsync(FacilityLiveEvents.Sample);

        await using var late = await OpenAsync();
        var snapshot = Parse<FacilityLiveSnapshotDTO>(await late.NextAsync(FacilityLiveEvents.Snapshot));
        Assert.Contains(next.Id, snapshot.Samples.Select(s => s.Id));
    }

    [Fact]
    public async Task ARiderWithTwoTranspondersShowsOnceByTheSessionStartedLast()
    {
        await SeedAsync();
        var spare = Session(anna, now.AddMinutes(-3), now.AddSeconds(-30));
        await SaveAsync(spare, Sample(spare, now.AddSeconds(-30), 5));
        await using var stream = await OpenAsync();
        var snapshot = Parse<FacilityLiveSnapshotDTO>(await stream.NextDataAsync(FacilityLiveEvents.Snapshot));
        Assert.Equal(spare.Id, Assert.Single(snapshot.Riders).SessionId);
        Assert.Equal(spare.Id, Assert.Single(snapshot.Samples).SessionId);
    }

    [Fact]
    public async Task SplitsAfterTheTransponderChangedHandsAreNotShownUnderThePreviousOwner()
    {
        await SeedAsync();
        // Anna gave the transponder away 30 s ago; the session stays hers, but the last splits are someone else's.
        var lent = Session(anna, now.AddMinutes(-3), now.AddSeconds(-5));
        lent.OwnedUntil = now.AddSeconds(-30);
        var hers = Sample(lent, now.AddSeconds(-30), 5);
        await SaveAsync(lent, hers, Sample(lent, now.AddSeconds(-25), 5), Sample(lent, now.AddSeconds(-5), 20));
        await using (var stream = await OpenAsync())
        {
            var snapshot = Parse<FacilityLiveSnapshotDTO>(await stream.NextDataAsync(FacilityLiveEvents.Snapshot));
            Assert.Equal(lent.Id, Assert.Single(snapshot.Riders).SessionId);
            Assert.Equal(hers.Id, Assert.Single(snapshot.Samples).Id);
        }

        await AllClosedAsync();

        // Once her own last passing is outside the window she is off the track, however long the new owner rides.
        await ChangeAsync(storage => storage.Set<RidingSession>().Single(s => s.Id == lent.Id).OwnedUntil = now.AddMinutes(-3));
        await using var later = await OpenAsync();
        Assert.Equal(riding.Id, Assert.Single(Parse<FacilityLiveSnapshotDTO>(
            await later.NextDataAsync(FacilityLiveEvents.Snapshot)).Riders).SessionId);
    }

    [Fact]
    public async Task ReopeningAStreamWaitsForTheReadDelayAndGetsAFreshSnapshot()
    {
        readDelay = TimeSpan.FromSeconds(1);
        await SeedAsync();
        // From before the first read, so a slow run can only make the time longer.
        var started = System.Diagnostics.Stopwatch.StartNew();
        await using (var first = await OpenAsync()) await first.NextDataAsync(FacilityLiveEvents.Snapshot);
        await AllClosedAsync();
        var next = Sample(riding, DateTime.UtcNow, 5);
        await SaveAsync(next);

        await using var second = await OpenAsync();
        var snapshot = Parse<FacilityLiveSnapshotDTO>(await second.NextDataAsync(FacilityLiveEvents.Snapshot));
        Assert.Contains(next.Id, snapshot.Samples.Select(s => s.Id));
        Assert.True(started.Elapsed > TimeSpan.FromMilliseconds(950), $"The feed read again after {started.Elapsed}.");
    }

    [Fact]
    public async Task EveryoneJoiningAnIdleFeedWaitsForItsNextRead()
    {
        readDelay = TimeSpan.FromSeconds(1);
        await SeedAsync();
        await using (var before = await OpenAsync()) await before.NextDataAsync(FacilityLiveEvents.Snapshot);
        await AllClosedAsync();
        await ChangeAsync(storage => storage.Set<StatsProfile>().Single(p => p.UserId == anna.UserId).IsPublic = false);

        // The second joins before the read the first one waits for: neither may see the riders from before.
        var feeds = factory.Services.GetRequiredService<FacilityLiveFeeds>();
        using var first = feeds.TryOpen(Facility, "first")!;
        using var second = feeds.TryOpen(Facility, "second")!;
        foreach (var viewer in new[] { first, second })
        {
            var item = Assert.Single((await viewer.NextAsync(TimeSpan.FromSeconds(10), cancel.Token))!);
            Assert.Equal(FacilityLiveEvents.Snapshot, item.EventType);
            Assert.Empty(Parse<FacilityLiveSnapshotDTO>(item).Riders);
        }
    }

    [Fact]
    public async Task AFeedWithoutViewersIsDroppedAfterARefreshInterval()
    {
        refresh = TimeSpan.FromSeconds(1);
        await SeedAsync();
        var feeds = factory.Services.GetRequiredService<FacilityLiveFeeds>();
        await using (var stream = await OpenAsync()) await stream.NextDataAsync(FacilityLiveEvents.Snapshot);
        Assert.Equal(1, feeds.RunningFeeds);
        while (feeds.RunningFeeds > 0) await Task.Delay(50, cancel.Token);
        await using var again = await OpenAsync();
        await again.NextDataAsync(FacilityLiveEvents.Snapshot);
    }

    [Fact]
    public async Task TimesBeforeTheOpeningDateAreLeftOut()
    {
        await SeedAsync();
        factory.Visibility.OfficialFrom[Facility] = new DateTimeOffset(now.AddHours(1));
        await using var stream = await OpenAsync();
        var snapshot = Parse<FacilityLiveSnapshotDTO>(await stream.NextDataAsync(FacilityLiveEvents.Snapshot));
        Assert.Empty(snapshot.Riders);
        Assert.Empty(snapshot.Samples);
        Assert.Empty(snapshot.Entries);
    }

    [Fact]
    public async Task LiveTimingOffAndHiddenFacilitiesAreRefusedExceptToPlatformAdmins()
    {
        await SeedAsync();
        factory.Visibility.LiveTimingOff[Facility] = true;
        await AssertRefused(HttpStatusCode.Forbidden, "facility.live_timing_off");
        await using (var admin = await OpenAsync(admin: true))
            Assert.Single(Parse<FacilityLiveSnapshotDTO>(await admin.NextDataAsync(FacilityLiveEvents.Snapshot)).Riders);

        factory.Visibility.Hide(Facility);
        await AssertRefused(HttpStatusCode.PaymentRequired, "facility.subscription_inactive");
    }

    [Fact]
    public async Task SwitchingLiveTimingOffEndsOpenStreams()
    {
        refresh = TimeSpan.FromSeconds(1);
        await SeedAsync();
        await using var stream = await OpenAsync();
        await stream.NextDataAsync(FacilityLiveEvents.Snapshot);
        factory.Visibility.LiveTimingOff[Facility] = true;
        await stream.EndAsync();
    }

    [Fact]
    public async Task StreamsPerAddressAreLimitedAndFreedWhenTheyClose()
    {
        maxPerAddress = 1;
        await SeedAsync();
        await using (var stream = await OpenAsync())
        {
            await stream.NextDataAsync(FacilityLiveEvents.Snapshot);
            using var refused = await SendAsync();
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            Assert.NotNull(refused.Headers.RetryAfter);
            // Only the entry the gateway appended counts: a client cannot get around the limit with its own header.
            using var spoofed = await SendAsync(forwarded: "198.51.100.7, 203.0.113.1");
            Assert.Equal(HttpStatusCode.OK, spoofed.StatusCode);
            using var again = await SendAsync(forwarded: "198.51.100.8, 203.0.113.1");
            Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
        }
        HttpStatusCode status;
        do
        {
            await Task.Delay(20, cancel.Token);
            using var reopened = await SendAsync();
            status = reopened.StatusCode;
        } while (status == HttpStatusCode.TooManyRequests);
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task AViewerThatFallsTooFarBehindIsCutOff()
    {
        using var viewer = new FacilityLiveViewer(factory.Services.GetRequiredService<FacilityLiveFeeds>(), Facility, "test");
        for (var i = 0; i <= FacilityLiveViewer.MaxPending; i++) viewer.Send([new SseItem<string>("{}", FacilityLiveEvents.Heartbeat)]);
        for (var i = 0; i < FacilityLiveViewer.MaxPending; i++)
            Assert.Single((await viewer.NextAsync(TimeSpan.FromSeconds(1), cancel.Token))!);
        Assert.Null(await viewer.NextAsync(TimeSpan.FromSeconds(1), cancel.Token));
    }

    /// <summary>Waits until the server has noticed that the test closed its streams.</summary>
    private async Task AllClosedAsync()
    {
        var feeds = factory.Services.GetRequiredService<FacilityLiveFeeds>();
        while (feeds.OpenStreams > 0) await Task.Delay(5, cancel.Token);
    }

    private async Task AssertRefused(HttpStatusCode status, string code)
    {
        using var response = await SendAsync();
        Assert.Equal(status, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel.Token));
        Assert.Equal(code, problem.RootElement.GetProperty("code").GetString());
    }

    private async Task<HttpResponseMessage> SendAsync(bool admin = false, string? forwarded = null)
    {
        var client = factory.CreateClient();
        if (admin)
        {
            client.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
            client.DefaultRequestHeaders.Add("X-Test-Role", "velotime.admin");
        }
        else client.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");
        if (forwarded is not null) client.DefaultRequestHeaders.Add("X-Forwarded-For", forwarded);
        return await client.GetAsync(Route, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
    }

    private async Task<OpenStream> OpenAsync(bool admin = false)
    {
        var response = await SendAsync(admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadAsStreamAsync(cancel.Token);
        return new(response, SseParser.Create(body).EnumerateAsync(cancel.Token).GetAsyncEnumerator(cancel.Token));
    }

    private Task HintAsync() =>
        factory.LiveHints.PublishAsync([new RiderLiveHint(anna.UserId, now, Facility)], CancellationToken.None);

    private Task SaveAsync(params object[] rows) => ChangeAsync(storage => storage.AddRange(rows));

    private async Task ChangeAsync(Action<StatisticsDbContext> change)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        change(storage);
        await storage.SaveChangesAsync();
    }

    private static object Named(SseItem<string> item)
    {
        var rider = Parse<FacilityLiveRiderDTO>(item);
        return new { rider.SessionId, rider.ProfileName };
    }

    private static T Parse<T>(SseItem<string> item) => JsonSerializer.Deserialize<T>(item.Data, Json)!;

    private static StatsProfile Profile(string name, bool isPublic) =>
        new() { UserId = Guid.NewGuid(), ProfileName = name, IsPublic = isPublic };

    private static RidingSession Session(StatsProfile? owner, DateTime start, DateTime end, Guid? facility = null) => new()
    {
        Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = facility ?? Facility, StartPassingId = Guid.NewGuid(),
        EndPassingId = Guid.NewGuid(), TimeStart = start, TimeEnd = end, PassingCount = 3, SampleCount = 2,
        StatsProfileUserId = owner?.UserId
    };

    private static Sample Sample(RidingSession session, DateTime end, double seconds) => new()
    {
        Id = Guid.NewGuid(), StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(), SessionId = session.Id,
        FacilityKey = session.FacilityId == Facility ? FacilityKey : ElsewhereKey,
        TransponderId = session.TransponderId, CoursePointStartId = Guid.NewGuid(), CoursePointEndId = Guid.NewGuid(),
        CourseLayoutId = Guid.NewGuid(), TimeStart = end.AddSeconds(-seconds), TimeEnd = end,
        Duration = TimeSpan.FromSeconds(seconds), Distance = 62.5, Speed = 62.5 / seconds, ClosedLoopDistanceMetres = 250
    };

    private StatisticsEntry Entry(RidingSession session, StatsProfile owner, DateTime end, double seconds, bool valid = true) => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = lap, StatisticsItemConfig = config, StatsProfile = owner,
        TransponderId = session.TransponderId, Facility = new() { Id = session.FacilityId }, SessionId = session.Id,
        TimeStart = end.AddSeconds(-seconds), TimeEnd = end, Duration = TimeSpan.FromSeconds(seconds),
        Speed = 250 / seconds, DistanceMetres = 250, IsValid = valid,
        InvalidReason = valid ? null : StatisticsEntryInvalidReason.BelowMinimumDuration
    };

    private sealed record OpenStream(HttpResponseMessage Response, IAsyncEnumerator<SseItem<string>> Events) : IAsyncDisposable
    {
        public async Task<SseItem<string>> NextAsync(string? type)
        {
            Assert.True(await Events.MoveNextAsync(), "The stream ended early.");
            if (type is not null) Assert.Equal(type, Events.Current.EventType);
            return Events.Current;
        }

        /// <summary>The next event that is not a heartbeat, which must be a <paramref name="type"/>. Also for the first snapshot:
        /// it waits for a database read, and a slow one lets heartbeats out first.</summary>
        public async Task<SseItem<string>> NextDataAsync(string type)
        {
            SseItem<string> item;
            do item = await NextAsync(null); while (item.EventType == FacilityLiveEvents.Heartbeat);
            Assert.Equal(type, item.EventType);
            return item;
        }

        /// <summary>Reads until the server ends the stream; the test's timeout fails it otherwise.</summary>
        public async Task EndAsync()
        {
            while (await Events.MoveNextAsync()) { }
        }

        public async ValueTask DisposeAsync()
        {
            Response.Dispose();
            try { await Events.DisposeAsync(); }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }
}

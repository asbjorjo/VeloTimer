using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using VeloTime.Module.Facilities.Interface.Messages;
using VeloTime.Module.Statistics.Handlers;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Timing.Interface.Messages;
using StatisticsMetrics = VeloTime.Module.Statistics.Metrics;
using VeloTime.TestSupport;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Workers.Test;

/// <summary>The recompute worker's step against PostgreSQL: claiming, derivation, idempotence and failure backoff.</summary>
public sealed class StatisticsRecomputePostgreSqlTests : IAsyncLifetime
{
    // Sub-microsecond instants: PostgreSQL keeps microseconds, so every derived time must come from the stored fact.
    private static readonly DateTime T0 = new DateTime(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc).AddTicks(3);
    private static readonly Guid Installation = Guid.NewGuid();
    private static readonly Guid Facility = Guid.NewGuid();
    private static readonly Guid FinishLoop = Guid.NewGuid();
    private static readonly Guid Finish = Guid.NewGuid();
    private static readonly Guid Pursuit = Guid.NewGuid();

    private readonly string database = $"statistics_recompute_{Guid.NewGuid():N}";
    private readonly ServiceProvider services;
    private readonly Source source = new();
    private readonly Owners owners = new();
    private readonly RecordingRiderLiveHints hints = new();
    private readonly ManualTime time = new(new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero));
    private string admin = "";
    private string connection = "";

    public StatisticsRecomputePostgreSqlTests()
    {
        var collection = new ServiceCollection().AddMetrics();
        collection.AddHybridCache();
        services = collection.BuildServiceProvider();
    }

    public async Task InitializeAsync()
    {
        admin = IntegrationEnvironment.Get("VELOTIME_TEST_STATISTICS_POSTGRES") ?? "";
        if (string.IsNullOrWhiteSpace(admin)) return;
        await Sql(admin, $"CREATE DATABASE \"{database}\"");
        connection = new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString;
        await using var db = Db();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await services.DisposeAsync();
        if (connection.Length == 0) return;
        using var pool = new NpgsqlConnection(connection);
        NpgsqlConnection.ClearPool(pool);
        await Sql(admin, $"DROP DATABASE \"{database}\" WITH (FORCE)");
    }

    [PostgreSqlStatisticsFact]
    public async Task ReplayedPassingsAreQueuedAsReplayAndClaimedAfterLiveAndConfigurationWork()
    {
        await DefineLapAsync();
        var (live, configured, replayed) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        // Oldest first: the replay, then configuration work, then the live passing.
        await using (var db = Db())
        {
            await new PassingRecordedHandler(db, new StatisticsRecomputeSignal(), Metrics(), NullLogger<PassingRecordedHandler>.Instance, time)
            {
                Context = WorkerHandlerTests.TestConsumerContext.Create(new Dictionary<string, object>
                    { [PassingRecordedV1.ReplayHeader] = Guid.NewGuid().ToString() })
            }.OnHandle(new PassingRecordedV1(Guid.NewGuid(), Installation, FinishLoop, replayed, T0, false, false, false), CancellationToken.None);
        }
        await using (var db = Db())
        {
            StatisticsRecomputeScheduler.Transponder(db, configured, null, null, RecomputeReason.Configuration);
            await db.SaveChangesAsync();
        }
        await RecordAsync(live, 0);

        await using (var db = Db())
        {
            var reasons = await db.Set<RecomputeRequest>().ToDictionaryAsync(r => r.TransponderId!.Value, r => r.Reason);
            Assert.Equal(RecomputeReason.Replay, reasons[replayed]);
            Assert.Equal(RecomputeReason.Passing, reasons[live]);
        }
        Assert.Equal(live, (await StepAsync()).TransponderId);
        Assert.Equal(configured, (await StepAsync()).TransponderId);
        Assert.Equal(replayed, (await StepAsync()).TransponderId);
    }

    [PostgreSqlStatisticsFact]
    public async Task ReplayedPassingsOfATransponderShareOneRequestAndDeriveWhatLivePassingsDo()
    {
        await DefineLapAsync();
        var (replayed, live) = (Guid.NewGuid(), Guid.NewGuid());
        // Out of order on purpose: the shared request covers the earliest to the latest instant.
        await ReplayAsync(replayed, 20, 0, 41);
        await RecordAsync(live, 0, 20, 41);

        await using (var db = Db())
        {
            var request = Assert.Single(await db.Set<RecomputeRequest>().Where(r => r.TransponderId == replayed).ToListAsync());
            Assert.Equal(RecomputeReason.Replay, request.Reason);
            Assert.Equal(2, request.ClaimPriority);
            Assert.Equal((Stored(T0), Stored(T0.AddSeconds(41))), (request.FromUtc, request.ToUtc));
            // Live passings keep one request each.
            Assert.Equal(3, await db.Set<RecomputeRequest>().CountAsync(r => r.TransponderId == live));
        }

        Assert.Equal(live, (await StepAsync()).TransponderId);
        Assert.Equal(replayed, (await StepAsync()).TransponderId);
        Assert.Equal(RecomputeStepOutcome.Idle, (await StepAsync()).Outcome);
        await using var verify = Db();
        var laps = await verify.Set<StatisticsEntry>().GroupBy(e => e.TransponderId)
            .ToDictionaryAsync(g => g.Key, g => g.OrderBy(e => e.TimeEnd).Select(e => e.Duration).ToList());
        Assert.Equal(2, laps[replayed].Count);
        Assert.Equal(laps[live], laps[replayed]);
    }

    [PostgreSqlStatisticsFact]
    public async Task AReplayedPassingNeverWidensARequestBeingRecomputedOrRetrying()
    {
        await DefineLapAsync();
        var rider = Guid.NewGuid();
        await ReplayAsync(rider, 0);

        // The worker holds the row while it recomputes: a passing arriving meanwhile gets a row of its own.
        await using (var worker = Db())
        {
            await using var claim = await worker.Database.BeginTransactionAsync();
            await worker.Database.ExecuteSqlAsync($"SELECT id FROM statistics.recompute_request WHERE transponder_id = {rider} FOR UPDATE");
            await ReplayAsync(rider, 20);
            await claim.RollbackAsync();
        }
        await using (var db = Db())
            Assert.Equal(2, await db.Set<RecomputeRequest>().CountAsync(r => r.TransponderId == rider));

        // A row backing off after a failure keeps its range; the next passing widens the other, pending one.
        await using (var db = Db())
        {
            var first = await db.Set<RecomputeRequest>().Where(r => r.TransponderId == rider).MinAsync(r => r.Id);
            await db.Set<RecomputeRequest>().Where(r => r.Id != first && r.TransponderId == rider).ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Attempts, 1).SetProperty(r => r.NotBeforeUtc, time.GetUtcNow().UtcDateTime.AddMinutes(1)));
        }
        await ReplayAsync(rider, 41);
        await using var verify = Db();
        var ranges = await verify.Set<RecomputeRequest>().Where(r => r.TransponderId == rider).OrderBy(r => r.Id)
            .Select(r => new { r.FromUtc, r.ToUtc, r.Attempts }).ToListAsync();
        Assert.Equal(2, ranges.Count);
        Assert.Equal((Stored(T0), Stored(T0.AddSeconds(41)), 0), (ranges[0].FromUtc, ranges[0].ToUtc, ranges[0].Attempts));
        Assert.Equal((Stored(T0.AddSeconds(20)), Stored(T0.AddSeconds(20)), 1), (ranges[1].FromUtc, ranges[1].ToUtc, ranges[1].Attempts));
    }

    [PostgreSqlStatisticsFact]
    public async Task PassingsDeriveLapsAndAFullReplayChangesNoRowOrId()
    {
        var rider = Guid.NewGuid();
        var lap = await DefineLapAsync();
        await RecordAsync(rider, 0, 20, 41);

        Assert.Equal(RecomputeStepOutcome.Recomputed, (await StepAsync()).Outcome);

        await using (var db = Db())
        {
            Assert.Empty(await db.Set<RecomputeRequest>().ToListAsync());
            var facts = await db.Set<PassingFact>().OrderBy(f => f.Time).ToListAsync();
            var entries = await db.Set<StatisticsEntry>().OrderBy(e => e.TimeEnd).ToListAsync();
            Assert.Equal(2, entries.Count);
            Assert.All(entries, e => Assert.Equal(lap.Key, e.StatisticsItemConfigKey));
            Assert.Equal(facts[0].Time, entries[0].TimeStart);
            Assert.Equal(facts[2].Time, entries[1].TimeEnd);
            Assert.Equal(DeterministicId.SimpleEntry(lap.Id, facts[1].PassingId, facts[2].PassingId), entries[1].Id);
            Assert.Equal(2, await db.Set<Sample>().CountAsync());
        }
        var before = await SnapshotAsync();

        // A full-range replay (as a definition change requests) splits per transponder and rebuilds identically.
        await using (var db = Db())
        {
            StatisticsRecomputeScheduler.All(db, RecomputeReason.Manual, null);
            await db.SaveChangesAsync();
        }
        Assert.Equal(RecomputeStepOutcome.Expanded, (await StepAsync()).Outcome);
        Assert.Equal(rider, (await StepAsync()).TransponderId);
        Assert.Equal(RecomputeStepOutcome.Idle, (await StepAsync()).Outcome);
        Assert.Equal(before, await SnapshotAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task LatePassingInsideASessionRebuildsOnlyThatSession()
    {
        var rider = Guid.NewGuid();
        await DefineLapAsync();
        await RecordAsync(rider, 0, 40);
        await StepAsync();
        await using (var db = Db())
            Assert.Equal(TimeSpan.FromSeconds(40), Assert.Single(await db.Set<StatisticsEntry>().ToListAsync()).Duration);

        await RecordAsync(rider, 19);
        Assert.Equal(RecomputeStepOutcome.Recomputed, (await StepAsync()).Outcome);

        await using var verify = Db();
        var entries = await verify.Set<StatisticsEntry>().OrderBy(e => e.TimeEnd).ToListAsync();
        Assert.Equal([TimeSpan.FromSeconds(19), TimeSpan.FromSeconds(21)], entries.Select(e => e.Duration));
        Assert.Equal(2, await verify.Set<Sample>().CountAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task SessionsArePersistedAndALatePassingAcrossTheGapMergesThem()
    {
        var rider = Guid.NewGuid();
        await DefineLapAsync();
        await RecordAsync(rider, 0, 20, 80 * 60, 80 * 60 + 20);
        await StepAsync();

        await using (var db = Db())
        {
            var sessions = await db.Set<RidingSession>().OrderBy(s => s.TimeStart).ToListAsync();
            var facts = await db.Set<PassingFact>().OrderBy(f => f.Time).ToListAsync();
            Assert.Equal(2, sessions.Count);
            Assert.Equal([DeterministicId.Session(facts[0].PassingId), DeterministicId.Session(facts[2].PassingId)],
                sessions.Select(s => s.Id));
            Assert.All(sessions, s =>
            {
                Assert.Equal((rider, Facility), (s.TransponderId, s.FacilityId));
                Assert.Equal((2, 1, 250d), (s.PassingCount, s.SampleCount, s.DistanceMetres));
            });
            Assert.Equal(facts[3].Time, sessions[1].TimeEnd);
            var samples = await db.Set<Sample>().OrderBy(x => x.TimeStart).ToListAsync();
            Assert.Equal([sessions[0].Id, sessions[1].Id], samples.Select(x => x.SessionId));
            var entries = await db.Set<StatisticsEntry>().OrderBy(e => e.TimeStart).ToListAsync();
            Assert.Equal([sessions[0].Id, sessions[1].Id], entries.Select(e => e.SessionId));
        }

        // A late passing 40 minutes in bridges the one-hour gap: one session under the first passing's ID.
        await RecordAsync(rider, 40 * 60);
        Assert.Equal(RecomputeStepOutcome.Recomputed, (await StepAsync()).Outcome);

        await using var verify = Db();
        var merged = Assert.Single(await verify.Set<RidingSession>().ToListAsync());
        var first = await verify.Set<PassingFact>().OrderBy(f => f.Time).FirstAsync();
        Assert.Equal(DeterministicId.Session(first.PassingId), merged.Id);
        Assert.Equal((5, 4, 1000d), (merged.PassingCount, merged.SampleCount, merged.DistanceMetres));
        Assert.All(await verify.Set<Sample>().ToListAsync(), x => Assert.Equal(merged.Id, x.SessionId));
        Assert.All(await verify.Set<StatisticsEntry>().ToListAsync(), e => Assert.Equal(merged.Id, e.SessionId));
    }

    [PostgreSqlStatisticsFact]
    public async Task SessionsCarryTheOwnerAtTheirStartMovingTimeTopSpeedAndValidCount()
    {
        var rider = Guid.NewGuid();
        var owner = Guid.NewGuid();
        // Owned for the first session only; the second starts after the period ends.
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddMinutes(-1)), new DateTimeOffset(T0.AddMinutes(10))));
        await DefineLapAsync();
        // 20 s lap, a 3-minute stop on the infield, a 25 s lap; then a second session two hours later.
        await RecordAsync(rider, 0, 20, 200, 225, 7200, 7220);
        await StepAsync();

        await using var db = Db();
        var sessions = await db.Set<RidingSession>().OrderBy(s => s.TimeStart).ToListAsync();
        Assert.Equal(2, sessions.Count);
        var first = sessions[0];
        Assert.Equal(owner, first.StatsProfileUserId);
        Assert.Equal(TimeSpan.FromSeconds(45), first.MovingTime); // the 180 s pause is left out
        Assert.Equal(250d / 20, first.MaxSpeed, 9);
        Assert.Equal(3, first.ValidEntryCount); // the lap item has no duration limit, so the 180 s lap counts
        Assert.Null(sessions[1].StatsProfileUserId);
        Assert.Equal(1, sessions[1].ValidEntryCount);
    }

    [PostgreSqlStatisticsFact]
    public async Task ACommittedRecomputeHintsTheOwnerOfARecentSessionOnly()
    {
        var rider = Guid.NewGuid();
        var owner = Guid.NewGuid();
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddMinutes(-1)), null));
        var unowned = Guid.NewGuid();
        await DefineLapAsync();
        await RecordAsync(rider, 0, 20, 41);
        await RecordAsync(unowned, 0, 20);

        await StepAsync();
        await StepAsync();
        var hint = Assert.Single(hints.Published);
        Assert.Equal(owner, hint.RiderId);
        Assert.Equal(DateTimeKind.Utc, hint.LatestPassingUtc.Kind);
        await using (var db = Db())
            Assert.Equal((await db.Set<PassingFact>().Where(f => f.TransponderId == rider).MaxAsync(f => f.Time)), hint.LatestPassingUtc);

        // A recompute of a session that ended before the window sends nothing.
        hints.Published.Clear();
        time.Advance(TimeSpan.FromDays(1));
        await RecordAsync(rider, 60);
        await StepAsync();
        Assert.Empty(hints.Published);
    }

    [PostgreSqlStatisticsFact]
    public async Task CourseConfigChangeRecomputesOnlyTranspondersAtThatFacility()
    {
        var other = Guid.NewGuid();
        var otherFacility = Guid.NewGuid();
        var moved = Guid.NewGuid();
        source.Assignments[other] = [new() { FacilityId = otherFacility }];
        // Served this facility until T0 + 60 s, then the other facility.
        source.Assignments[moved] =
        [
            new() { FacilityId = Facility, ValidToUtc = T0.AddSeconds(60) },
            new() { FacilityId = otherFacility, ValidFromUtc = T0.AddSeconds(60) }
        ];
        var here = Guid.NewGuid();
        var elsewhere = Guid.NewGuid();
        var beforeMove = Guid.NewGuid();
        var afterMove = Guid.NewGuid();
        await DefineLapAsync();
        await RecordAsync(here, 0, 20);
        await RecordAtAsync(other, elsewhere, 0, 20);
        await RecordAtAsync(moved, beforeMove, 0, 20);
        await RecordAtAsync(moved, afterMove, 100, 120);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        await ChangeCourseConfigAsync(Facility, null, null);
        Assert.Equal(RecomputeStepOutcome.Expanded, (await StepAsync()).Outcome);

        Assert.Equal(new[] { here, beforeMove }.Order(), await DirtyTranspondersAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task CourseConfigChangeKeepsInstallationsInScopeWhenTheirHistoryCannotBeRead()
    {
        var other = Guid.NewGuid();
        source.Assignments[other] = [new() { FacilityId = Guid.NewGuid() }];
        var here = Guid.NewGuid();
        var elsewhere = Guid.NewGuid();
        await DefineLapAsync();
        await RecordAsync(here, 0, 20);
        await RecordAtAsync(other, elsewhere, 0, 20);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        await ChangeCourseConfigAsync(Facility, null, null);
        source.Failure = new HttpRequestException("Timing unavailable");
        Assert.Equal(RecomputeStepOutcome.Expanded, (await StepAsync()).Outcome);

        Assert.Equal(new[] { here, elsewhere }.Order(), await DirtyTranspondersAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task CourseConfigChangeOnlyMarksTranspondersWithFactsInTheAffectedRange()
    {
        var early = Guid.NewGuid();
        var late = Guid.NewGuid();
        await DefineLapAsync();
        await RecordAsync(early, 0, 20);
        await RecordAsync(late, 3600, 3620);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        await ChangeCourseConfigAsync(Facility, T0.AddSeconds(1800), null);
        Assert.Equal(RecomputeStepOutcome.Expanded, (await StepAsync()).Outcome);

        Assert.Equal([late], await DirtyTranspondersAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task FailureRollsBackAndBacksOffUntilDue()
    {
        var rider = Guid.NewGuid();
        await DefineLapAsync();
        await RecordAsync(rider, 0, 20);
        source.Failure = new HttpRequestException("Timing unavailable");

        var failed = await StepAsync();

        Assert.Equal(RecomputeStepOutcome.Failed, failed.Outcome);
        Assert.Equal(rider, failed.TransponderId);
        await using (var db = Db())
        {
            Assert.Empty(await db.Set<Sample>().ToListAsync());
            var requests = await db.Set<RecomputeRequest>().ToListAsync();
            Assert.Equal(2, requests.Count);
            Assert.All(requests, r =>
            {
                Assert.Equal(1, r.Attempts);
                Assert.Equal(time.GetUtcNow().UtcDateTime + TimeSpan.FromSeconds(5), r.NotBeforeUtc);
                Assert.Contains("Timing unavailable", r.LastError);
            });
        }
        Assert.Equal(RecomputeStepOutcome.Idle, (await StepAsync()).Outcome);

        source.Failure = null;
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(RecomputeStepOutcome.Recomputed, (await StepAsync()).Outcome);
        await using var verify = Db();
        Assert.Single(await verify.Set<StatisticsEntry>().ToListAsync());
        Assert.Empty(await verify.Set<RecomputeRequest>().ToListAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task SessionBestMultiKeepsOnlyTheFastestWindowAndFollowsAManualInvalidation()
    {
        var rider = Guid.NewGuid();
        var lap = await DefineLapAsync();
        MultiStatisticsItemConfig all, best;
        await using (var db = Db())
        {
            var item = new StatisticsItem { Id = Guid.NewGuid(), Name = "500m", Distance = 500 };
            var longItem = new StatisticsItem { Id = Guid.NewGuid(), Name = "3000m", Distance = 3000 };
            all = new MultiStatisticsItemConfig { Id = Guid.NewGuid(), StatisticsItem = item, StatisticsItemId = item.Id,
                ParentConfig = null!, ParentConfigId = lap.Id, Repetitions = 2 };
            best = new MultiStatisticsItemConfig { Id = Guid.NewGuid(), StatisticsItem = longItem, StatisticsItemId = longItem.Id,
                ParentConfig = null!, ParentConfigId = lap.Id, Repetitions = 2, SessionBestOnly = true };
            db.AddRange(all, best);
            db.Add(StatisticsConfigVersioning.Initial(item, all, null, DateTime.UtcNow));
            db.Add(StatisticsConfigVersioning.Initial(longItem, best, null, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        // Laps of 20, 18, 19 and 22 s: windows of 38, 37 and 41 s.
        await RecordAsync(rider, 0, 20, 38, 57, 79);
        await StepAsync();

        async Task<List<StatisticsEntry>> Windows(Guid configId)
        {
            await using var db = Db();
            return await db.Set<StatisticsEntry>().Where(e => e.StatisticsItemConfig.Id == configId).OrderBy(e => e.TimeEnd).ToListAsync();
        }
        Assert.Equal(3, (await Windows(all.Id)).Count);
        var kept = Assert.Single(await Windows(best.Id));
        Assert.Equal(TimeSpan.FromSeconds(37), kept.Duration);

        await using (var db = Db())
        {
            var stored = await db.Set<StatisticsEntry>().SingleAsync(e => e.Id == kept.Id);
            stored.IsValid = false;
            stored.InvalidReason = StatisticsEntryInvalidReason.ManuallyInvalidated;
            stored.ManualInvalidationChangedAtUtc = DateTimeOffset.UtcNow;
            stored.ManualInvalidationChangedByUserId = Guid.NewGuid();
            StatisticsRecomputeScheduler.All(db, RecomputeReason.Manual, null);
            await db.SaveChangesAsync();
        }
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        var after = await Windows(best.Id);
        Assert.Equal(2, after.Count);
        Assert.Contains(after, e => e.Id == kept.Id && e.InvalidReason == StatisticsEntryInvalidReason.ManuallyInvalidated);
        Assert.Contains(after, e => e.IsValid && e.Duration == TimeSpan.FromSeconds(38));
    }

    private async Task<SimpleStatisticsItemConfig> DefineLapAsync()
    {
        await using var db = Db();
        var item = new StatisticsItem { Id = Guid.NewGuid(), Name = "Lap", Distance = 250 };
        var config = new SimpleStatisticsItemConfig
        {
            Id = Guid.NewGuid(), StatisticsItem = item, StatisticsItemId = item.Id, CoursePointStart = Finish, CoursePointEnd = Finish
        };
        db.Add(config);
        db.Add(StatisticsConfigVersioning.Initial(item, config, null, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return config;
    }

    private Task RecordAsync(Guid rider, params int[] seconds) => RecordAtAsync(Installation, rider, seconds);

    private async Task RecordAtAsync(Guid installation, Guid rider, params int[] seconds)
    {
        foreach (var second in seconds)
        {
            await using var db = Db();
            await new PassingRecordedHandler(db, new StatisticsRecomputeSignal(), Metrics(), NullLogger<PassingRecordedHandler>.Instance, time)
                .OnHandle(new PassingRecordedV1(Guid.NewGuid(), installation, FinishLoop, rider,
                    T0.AddSeconds(second), false, false, false), CancellationToken.None);
        }
    }

    /// <summary>Records passings through the replay lane (the <see cref="PassingRecordedV1.ReplayHeader"/> is set).</summary>
    private async Task ReplayAsync(Guid rider, params int[] seconds)
    {
        foreach (var second in seconds)
        {
            await using var db = Db();
            await new PassingRecordedHandler(db, new StatisticsRecomputeSignal(), Metrics(), NullLogger<PassingRecordedHandler>.Instance, time)
            {
                Context = WorkerHandlerTests.TestConsumerContext.Create(new Dictionary<string, object>
                    { [PassingRecordedV1.ReplayHeader] = Guid.NewGuid().ToString() })
            }.OnHandle(new PassingRecordedV1(Guid.NewGuid(), Installation, FinishLoop, rider, T0.AddSeconds(second), false, false, false),
                CancellationToken.None);
        }
    }

    /// <summary>An instant as PostgreSQL stores it (whole microseconds).</summary>
    private static DateTime Stored(DateTime value) => value.AddTicks(-(value.Ticks % 10));

    private async Task<RecomputeStepResult> StepAsync()
    {
        await using var db = Db();
        var history = new StatisticsConfigurationHistory(services.GetRequiredService<HybridCache>(), source);
        await history.EvictAsync([Installation, .. source.Assignments.Keys], [Facility]);
        return await new StatisticsRecomputeService(db, history, new StatisticsOwnershipService(db, owners),
            Microsoft.Extensions.Options.Options.Create(new StatisticsRecomputeOptions()),
            Microsoft.Extensions.Options.Options.Create(new RiderLiveOptions()), hints,
            Metrics(), NullLogger<StatisticsRecomputeService>.Instance, time).ProcessNextAsync(CancellationToken.None);
    }

    private async Task ChangeCourseConfigAsync(Guid facility, DateTime? from, DateTime? to)
    {
        await using var db = Db();
        var history = new StatisticsConfigurationHistory(services.GetRequiredService<HybridCache>(), source);
        await new CourseConfigChangedHandler(db, history, new StatisticsRecomputeSignal(), NullLogger<CourseConfigChangedHandler>.Instance)
            .OnHandle(new CourseConfigChangedV1(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, facility,
                CourseConfigChangeKind.LayoutRevision, from, to, null, []), CancellationToken.None);
    }

    private async Task<List<Guid>> DirtyTranspondersAsync()
    {
        await using var db = Db();
        var requests = await db.Set<RecomputeRequest>().ToListAsync();
        Assert.All(requests, r => Assert.NotNull(r.TransponderId));
        return requests.Select(r => r.TransponderId!.Value).Distinct().Order().ToList();
    }

    private async Task<string> SnapshotAsync()
    {
        await using var db = Db();
        var sessions = await db.Set<RidingSession>().OrderBy(s => s.Id)
            .Select(s => $"{s.Id}|{s.TimeStart:O}|{s.TimeEnd:O}|{s.PassingCount}|{s.SampleCount}|{s.DistanceMetres}").ToListAsync();
        var samples = await db.Set<Sample>().OrderBy(s => s.Id)
            .Select(s => $"{s.Id}|{s.SessionId}|{s.TimeStart:O}|{s.TimeEnd:O}|{s.Distance}").ToListAsync();
        var entries = await db.Set<StatisticsEntry>().OrderBy(e => e.Id)
            .Select(e => $"{e.Id}|{e.SessionId}|{e.TimeStart:O}|{e.TimeEnd:O}|{e.Speed}|{e.IsValid}").ToListAsync();
        return string.Join("\n", sessions.Concat(samples).Concat(entries));
    }

    private StatisticsMetrics Metrics() => new(services.GetRequiredService<IMeterFactory>());

    private StatisticsDbContext Db() => new(new DbContextOptionsBuilder<StatisticsDbContext>()
        .UseNpgsql(connection, options => options.MigrationsHistoryTable("__ef_migrations_history", "ef"))
        .UseSnakeCaseNamingConvention().Options);

    private static async Task Sql(string connectionString, string sql)
    {
        await using var raw = new NpgsqlConnection(connectionString);
        await raw.OpenAsync();
        await using var command = new NpgsqlCommand(sql, raw);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class Source : IStatisticsConfigurationSource
    {
        public Exception? Failure { get; set; }
        public Dictionary<Guid, List<InstallationFacilityVersion>> Assignments { get; } = [];

        public Task<InstallationFacilityHistory> GetInstallationAsync(Guid installationId, CancellationToken cancellationToken) =>
            Failure is { } failure ? Task.FromException<InstallationFacilityHistory>(failure)
                : Task.FromResult(new InstallationFacilityHistory
                {
                    InstallationId = installationId,
                    Assignments = Assignments.TryGetValue(installationId, out var assignments) ? assignments : [new() { FacilityId = Facility }]
                });

        public Task<FacilityCourseHistory> GetFacilityCourseAsync(Guid facilityId, CancellationToken cancellationToken) =>
            Task.FromResult(new FacilityCourseHistory
            {
                FacilityId = facilityId,
                Associations = [new() { TimingPointId = FinishLoop, CoursePointId = Finish }],
                Layouts =
                [
                    CourseLayoutVersion.Unbounded(Guid.NewGuid(),
                    [
                        new() { Order = 0, StartPointId = Finish, EndPointId = Pursuit, Length = 125 },
                        new() { Order = 1, StartPointId = Pursuit, EndPointId = Finish, Length = 125 }
                    ])
                ]
            });
    }

    private sealed class Owners : ITransponderOwnershipReader
    {
        public List<VeloTime.Module.Timing.Interface.Data.TransponderOwnershipDTO> Periods { get; } = [];

        public Task<IReadOnlyList<VeloTime.Module.Timing.Interface.Data.TransponderOwnershipDTO>> ReadAsync(
            Guid transponderId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<VeloTime.Module.Timing.Interface.Data.TransponderOwnershipDTO>>(
                Periods.Where(p => p.TransponderId == transponderId).ToList());
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan by) => current += by;
    }
}

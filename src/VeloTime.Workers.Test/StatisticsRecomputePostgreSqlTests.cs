using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using VeloTime.Module.Facilities.Interface.Messages;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Handlers;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Timing.Interface.Messages;
using StatisticsMetrics = VeloTime.Module.Statistics.Metrics;
using VeloTime.TestSupport;
using VeloTime.Module.Statistics.Interface.Data;

using VeloTime.Module.Statistics.Interface.Messages;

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
    private ILogger<StatisticsRecomputeService> log = NullLogger<StatisticsRecomputeService>.Instance;
    private readonly RecordingRiderLiveHints hints = new();
    private readonly RecordingEvents events = new();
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
    public async Task TheLiveScopeClaimsOnlyLivePassingsAndTheBackgroundScopeEverythingElse()
    {
        await DefineLapAsync();
        var (live, configured, replayed) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ReplayAsync(replayed, 0);
        await using (var db = Db())
        {
            StatisticsRecomputeScheduler.Transponder(db, configured, null, null, RecomputeReason.Configuration);
            // A range-wide request: only the background scope expands it.
            StatisticsRecomputeScheduler.All(db, RecomputeReason.Manual, null);
            await db.SaveChangesAsync();
        }
        await RecordAsync(live, 0);

        Assert.Equal(live, (await StepAsync(claims: RecomputeClaimScope.Live)).TransponderId);
        Assert.Equal(RecomputeStepOutcome.Idle, (await StepAsync(claims: RecomputeClaimScope.Live)).Outcome);

        await RecordAsync(live, 20);
        Assert.Equal(RecomputeStepOutcome.Expanded, (await StepAsync(claims: RecomputeClaimScope.Background)).Outcome);
        Assert.Equal(configured, (await StepAsync(claims: RecomputeClaimScope.Background)).TransponderId);
        var background = new List<Guid?>();
        RecomputeStepResult step;
        while ((step = await StepAsync(claims: RecomputeClaimScope.Background)).Outcome != RecomputeStepOutcome.Idle)
            background.Add(step.TransponderId);
        // The manual request expanded to every transponder with facts, the live rider included; the rider's live
        // passing stays for the live scope, which never takes on the full-history request.
        Assert.Contains(replayed, background);
        Assert.Contains(live, background);
        await using (var db = Db())
            Assert.Equal([RecomputeReason.Passing], await db.Set<RecomputeRequest>().Select(r => r.Reason).ToListAsync());
        Assert.Equal(live, (await StepAsync(claims: RecomputeClaimScope.Live)).TransponderId);
        Assert.Equal(RecomputeStepOutcome.Idle, (await StepAsync()).Outcome);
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
    public async Task AClaimSkipsATransponderAnotherWorkerIsRecomputingInsteadOfWaiting()
    {
        await DefineLapAsync();
        var (busy, free) = (Guid.NewGuid(), Guid.NewGuid());
        // Oldest first, so the busy transponder's request is first in claim order.
        await RecordAsync(busy, 0, 20);
        await RecordAsync(free, 0, 20);

        // Another worker holds the busy transponder's lock, as during a long full-history recompute.
        await using (var other = Db())
        {
            await using var holding = await other.Database.BeginTransactionAsync();
            await StatisticsLocks.LockTransponderAsync(other, busy, CancellationToken.None);

            var claim = StepAsync();
            Assert.Same(claim, await Task.WhenAny(claim, Task.Delay(TimeSpan.FromSeconds(10))));
            Assert.Equal(free, (await claim).TransponderId);
            Assert.Equal(RecomputeStepOutcome.Idle, (await StepAsync()).Outcome);
            await holding.RollbackAsync();
        }

        Assert.Equal(busy, (await StepAsync()).TransponderId);
        Assert.Equal(RecomputeStepOutcome.Idle, (await StepAsync()).Outcome);
    }

    [PostgreSqlStatisticsFact]
    public async Task AClaimSkipsATransponderWhoseOwnerAnotherWorkerIsRecomputingInsteadOfWaiting()
    {
        await DefineLapAsync();
        var (owner, other) = (Guid.NewGuid(), Guid.NewGuid());
        var (shared, free) = (Guid.NewGuid(), Guid.NewGuid());
        owners.Periods.Add(new(Guid.NewGuid(), shared, owner, new DateTimeOffset(T0.AddMinutes(-1)), null));
        owners.Periods.Add(new(Guid.NewGuid(), free, other, new DateTimeOffset(T0.AddMinutes(-1)), null));
        // Oldest first, so the shared owner's transponder is first in claim order.
        await RecordAsync(shared, 0, 20);
        await RecordAsync(free, 0, 20);

        // Another worker recomputes a different transponder of the same owner and holds the owner's profile lock.
        await using (var worker = Db())
        {
            await using var holding = await worker.Database.BeginTransactionAsync();
            Assert.True(await StatisticsLocks.TryLockProfileAsync(worker, owner, CancellationToken.None));

            var claim = StepAsync();
            Assert.Same(claim, await Task.WhenAny(claim, Task.Delay(TimeSpan.FromSeconds(10))));
            Assert.Equal(free, (await claim).TransponderId);
            Assert.Equal(RecomputeStepOutcome.Idle, (await StepAsync()).Outcome);
            await holding.RollbackAsync();
        }

        var step = await StepAsync();
        Assert.Equal((RecomputeStepOutcome.Recomputed, shared), (step.Outcome, step.TransponderId));
        await using var verify = Db();
        Assert.True(await verify.Set<StatisticsEntry>().AnyAsync(e => e.StatsProfileUserId == owner));
    }

    [PostgreSqlStatisticsFact]
    public async Task ABackgroundRecomputeLogsItsProgressAtInformationAndALivePassingOnlyAtDebug()
    {
        await DefineLapAsync();
        var (rider, other) = (Guid.NewGuid(), Guid.NewGuid());
        await RecordAsync(rider, 0, 20, 40);
        var logs = new ListLogger();
        log = logs;

        Assert.Equal(rider, (await StepAsync()).TransponderId);
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Information);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Debug && e.Message.Contains("for Passing"));

        await QueueFullRecomputeAsync(rider);
        await QueueFullRecomputeAsync(other);
        logs.Entries.Clear();
        Assert.Equal(rider, (await StepAsync()).TransponderId);
        var progress = Assert.Single(logs.Entries, e => e.Level == LogLevel.Information);
        Assert.Contains($"Recomputed transponder {rider} for Configuration (1 request(s))", progress.Message);
        Assert.Contains("3 passings in 1 chunk(s)", progress.Message);
        Assert.EndsWith("; 1 requests left in this lane", progress.Message);
    }

    private sealed class ListLogger : ILogger<StatisticsRecomputeService>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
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
    public async Task AFullRecomputeInSmallChunksRebuildsTheSameRowsAndSweepsRowsBetweenClusters()
    {
        var rider = Guid.NewGuid();
        await DefineLapAsync();
        // Four sessions more than the session gap apart, so four clusters.
        await RecordAsync(rider, 0, 20, 41, 4000, 4020, 4041, 8000, 8020, 8041, 12000, 12020, 12041);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        var before = await SnapshotAsync();
        Assert.Equal(4, await CountAsync<RidingSession>());

        // Two passings per chunk: each chunk widens to its whole cluster, and the result matches one piece.
        await QueueFullRecomputeAsync(rider);
        Assert.Equal(rider, (await StepAsync(chunkPassings: 2)).TransponderId);
        Assert.Equal(before, await SnapshotAsync());

        // Rows whose passings are gone lie between two chunks' clusters; the contiguous sweep still removes them.
        await using (var db = Db())
            await db.Set<PassingFact>().Where(f => f.TransponderId == rider && f.Time >= T0.AddSeconds(4000) && f.Time <= T0.AddSeconds(4041))
                .ExecuteDeleteAsync();
        await QueueFullRecomputeAsync(rider);
        Assert.Equal(rider, (await StepAsync(chunkPassings: 2)).TransponderId);
        Assert.Equal(3, await CountAsync<RidingSession>());
        var chunked = await SnapshotAsync();
        await QueueFullRecomputeAsync(rider);
        Assert.Equal(rider, (await StepAsync()).TransponderId);
        Assert.Equal(chunked, await SnapshotAsync());
    }

    private async Task QueueFullRecomputeAsync(Guid transponder)
    {
        await using var db = Db();
        StatisticsRecomputeScheduler.Transponder(db, transponder, null, null, RecomputeReason.Manual);
        await db.SaveChangesAsync();
    }

    private async Task<int> CountAsync<T>() where T : class
    {
        await using var db = Db();
        return await db.Set<T>().CountAsync();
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
    public async Task OwnedSessionsAreAnnouncedWhenCreatedAndWhenTheyChangeAfterClosingButNotWhileTheyGrow()
    {
        var rider = Guid.NewGuid();
        var owner = Guid.NewGuid();
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddMinutes(-1)), null));
        await DefineLapAsync();
        // Now is T0 + 6 h: the first session closed long ago, the second (10 minutes before now) is still open.
        var open = (int)TimeSpan.FromMinutes(5 * 60 + 50).TotalSeconds;
        await RecordAsync(rider, 0, 40);
        await StepAsync();
        await RecordAsync(rider, open, open + 40);
        await StepAsync();
        var created = events.Published.ToList();
        Assert.Equal([RidingSessionChange.Created, RidingSessionChange.Created], created.Select(e => e.Change));
        Assert.All(created, e => Assert.Equal((owner, Facility), (e.RiderId, e.FacilityId)));
        Assert.Equal(created[1].TimeEndUtc + TimeSpan.FromHours(1), created[1].ClosesAtUtc);

        // An open session grows quietly.
        events.Published.Clear();
        await RecordAsync(rider, open + 80);
        await StepAsync();
        Assert.Empty(events.Published);

        // A late passing inside the closed session changes it: announced again.
        await RecordAsync(rider, 19);
        await StepAsync();
        var updated = Assert.Single(events.Published);
        Assert.Equal((RidingSessionChange.Updated, created[0].SessionId), (updated.Change, updated.SessionId));

        // Both sessions stay owned; the second open one was never announced again while it grew.
        await using var db = Db();
        Assert.Equal(2, await db.Set<RidingSession>().CountAsync(s => s.StatsProfileUserId == owner));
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
        Assert.Null(first.OwnedUntil); // the period ended after the session
    }

    [PostgreSqlStatisticsFact]
    public async Task ASessionRecordsWhenItsOwnerGaveTheTransponderAway()
    {
        var (rider, owner, next) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        // Two adjoining periods of the owner count as one; the next owner takes over at 45 s.
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddMinutes(-1)), new DateTimeOffset(T0.AddSeconds(30))));
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddSeconds(30)), new DateTimeOffset(T0.AddSeconds(45))));
        owners.Periods.Add(new(Guid.NewGuid(), rider, next, new DateTimeOffset(T0.AddSeconds(45)), null));
        await DefineLapAsync();
        await RecordAsync(rider, 0, 20, 40);
        await StepAsync();
        await using (var before = Db())
            Assert.Null((await before.Set<RidingSession>().SingleAsync()).OwnedUntil);

        await RecordAsync(rider, 60);
        await StepAsync();
        await using var db = Db();
        var session = await db.Set<RidingSession>().SingleAsync();
        Assert.Equal((owner, Stored(T0.AddSeconds(45))), (session.StatsProfileUserId, session.OwnedUntil));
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
        Assert.Equal((owner, Facility), (hint.RiderId, hint.FacilityId));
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
    public async Task PowerBestsFollowASessionThatGrowsMergesAndChangesOwner()
    {
        await DefineLapAsync();
        var (rider, owner, next) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddMinutes(-1)), null));
        // 200 W up to 40 s, then 500 W: the harder part comes into the session as it grows.
        await RecordPowerAsync(owner, 0, 5000, second => second <= 40 ? 200 : 500);

        await RecordAsync(rider, 0, 20, 40);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) ;
        var first = Assert.Single(await PowerAsync());
        Assert.Equal((owner, 15, 200d), (first.UserId, first.Durations[2], first.Watts[2]));

        await RecordAsync(rider, 60, 80);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) ;
        var grown = Assert.Single(await PowerAsync());
        Assert.Equal((first.SessionId, 500d, Stored(T0.AddSeconds(80))), (grown.SessionId, grown.Watts[2], grown.TimeEnd));

        // A second session over an hour later, then a passing between them makes them one.
        await RecordAsync(rider, 4800, 4820);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) ;
        Assert.Equal(2, (await PowerAsync()).Count);
        await RecordAsync(rider, 2400);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) ;
        var merged = Assert.Single(await PowerAsync());
        Assert.Equal((Stored(T0), Stored(T0.AddSeconds(4820))), (merged.TimeStart, merged.TimeEnd));
        Assert.Equal(1200, merged.Durations[^1]);

        // The new owner has no recording: the earlier rider's power does not follow the session.
        owners.Periods.Clear();
        owners.Periods.Add(new(Guid.NewGuid(), rider, next, new DateTimeOffset(T0.AddMinutes(-1)), null));
        await RecordAsync(rider, 4840);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) ;
        Assert.Empty(await PowerAsync());
        await using var db = Db();
        Assert.Empty(await SessionPowerBests.StaleAsync(db, CancellationToken.None));
    }

    [PostgreSqlStatisticsFact]
    public async Task TheSweepFillsMissingPowerBestsAndDropsOrphans()
    {
        await DefineLapAsync();
        var (rider, owner) = (Guid.NewGuid(), Guid.NewGuid());
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddMinutes(-1)), null));
        await RecordAsync(rider, 0, 20, 40);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) ;
        // Stored without its bests, as by the release before.
        var recording = await RecordPowerAsync(owner, 0, 60, _ => 250);
        await using var provider = new ServiceCollection().AddScoped(_ => Db()).BuildServiceProvider();
        var sweep = new SessionPowerSweepWorker(provider.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<SessionPowerSweepWorker>.Instance);

        Assert.Equal(1, await sweep.RunAsync(CancellationToken.None));
        Assert.All(Assert.Single(await PowerAsync()).Watts, watts => Assert.Equal(250, watts, 1e-9));
        Assert.Equal(0, await sweep.RunAsync(CancellationToken.None));

        // A later upload without power leaves the bests; the row is worked out again once, then current.
        time.Advance(TimeSpan.FromHours(1));
        await RecordPowerAsync(owner, 0, 60, _ => null);
        Assert.Equal(1, await sweep.RunAsync(CancellationToken.None));
        Assert.NotEmpty(Assert.Single(await PowerAsync()).Durations);
        Assert.Equal(0, await sweep.RunAsync(CancellationToken.None));

        // Only the recording without power is left: a row that says there is nothing to show, not work for every round.
        await using (var db = Db())
        {
            await db.Set<DeviceRecording>().Where(r => r.Id == recording).ExecuteDeleteAsync();
            await db.Set<SessionPower>().ExecuteDeleteAsync();
        }
        Assert.Equal(1, await sweep.RunAsync(CancellationToken.None));
        Assert.Empty(Assert.Single(await PowerAsync()).Durations);
        Assert.Equal(0, await sweep.RunAsync(CancellationToken.None));

        await using (var db = Db()) await db.Set<DeviceRecording>().ExecuteDeleteAsync();
        Assert.Equal(1, await sweep.RunAsync(CancellationToken.None));
        Assert.Empty(await PowerAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task ARecomputeDuringAnUploadStillGetsItsPowerIntoTheNewWindow()
    {
        await DefineLapAsync();
        var (rider, owner) = (Guid.NewGuid(), Guid.NewGuid());
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddMinutes(-1)), null));
        await RecordAsync(rider, 0, 20, 40);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) ;

        // An upload that has stored its records and worked out the bests of the session as it was, not yet committed.
        await using var upload = Db();
        await using var transaction = await upload.Database.BeginTransactionAsync();
        await RecordPowerAsync(owner, 0, 120, _ => 300, upload);
        await SessionPowerBests.RefreshAsync(upload, owner, [new(owner, T0, T0.AddSeconds(120))], time.GetUtcNow().UtcDateTime, CancellationToken.None);
        await RecordAsync(rider, 60, 80);
        var step = StepAsync();
        // The recompute commits the longer session, then waits for the upload before it works out the bests.
        await using (var db = Db())
        {
            var end = Stored(T0.AddSeconds(80));
            for (var i = 0; i < 200 && !await db.Set<RidingSession>().AnyAsync(s => s.TimeEnd == end); i++) await Task.Delay(50);
            Assert.True(await db.Set<RidingSession>().AnyAsync(s => s.TimeEnd == end));
        }
        Assert.False(step.IsCompleted);
        await transaction.CommitAsync();
        await step;

        var power = Assert.Single(await PowerAsync());
        Assert.Equal(Stored(T0.AddSeconds(80)), power.TimeEnd);
        Assert.Equal([1, 5, 15, 30, 60], power.Durations);
    }

    [PostgreSqlStatisticsFact]
    public async Task TheSweepDropsPowerFromOutsideASessionThatShrank()
    {
        await DefineLapAsync();
        var (rider, owner) = (Guid.NewGuid(), Guid.NewGuid());
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddMinutes(-1)), null));
        await RecordAsync(rider, 0, 20, 40, 60, 80);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) ;
        // The recording lies only in the part the session has lost since, so the two no longer overlap.
        await RecordPowerAsync(owner, 2000, 1000, _ => 400);
        await using var db = Db();
        var session = await db.Set<RidingSession>().AsNoTracking().SingleAsync();
        db.Add(new SessionPower
        {
            SessionId = session.Id, UserId = owner, TimeStart = session.TimeStart, TimeEnd = T0.AddSeconds(4820),
            ComputedAt = time.GetUtcNow().UtcDateTime, Durations = [1], Watts = [400], Starts = [T0.AddSeconds(2000)]
        });
        await db.SaveChangesAsync();

        var stale = Assert.Single(await SessionPowerBests.StaleAsync(db, CancellationToken.None));
        await SessionPowerBests.RefreshCommittedAsync(db, [stale], time, CancellationToken.None);

        Assert.Empty(await PowerAsync());
        Assert.Empty(await SessionPowerBests.StaleAsync(db, CancellationToken.None));
    }

    [PostgreSqlStatisticsFact]
    public async Task TwoRidersRefreshingASessionThatChangesOwnerDoNotFail()
    {
        await DefineLapAsync();
        var (rider, before, after) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        owners.Periods.Add(new(Guid.NewGuid(), rider, before, new DateTimeOffset(T0.AddMinutes(-1)), null));
        await RecordAsync(rider, 0, 20, 40);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) ;
        await RecordPowerAsync(before, 0, 60, _ => 200);
        await RecordPowerAsync(after, 0, 60, _ => 300);
        var now = time.GetUtcNow().UtcDateTime;

        // The earlier owner's refresh has read the session as theirs and stored its row, but not committed.
        await using var first = Db();
        await using var transaction = await first.Database.BeginTransactionAsync();
        await SessionPowerBests.RefreshAsync(first, before, [new(before, T0, T0.AddSeconds(60))], now, CancellationToken.None);
        await using (var db = Db())
            await db.Set<RidingSession>().ExecuteUpdateAsync(s => s.SetProperty(x => x.StatsProfileUserId, after));
        await using var second = Db();
        await second.Database.OpenConnectionAsync();
        var process = ((NpgsqlConnection)second.Database.GetDbConnection()).ProcessID;
        var refresh = SessionPowerBests.RefreshCommittedAsync(second, [new(after, T0, T0.AddSeconds(60))], time, CancellationToken.None);
        await using (var db = Db())
        {
            Task<bool> WaitingAsync() => db.Database.SqlQuery<bool>(
                $"SELECT cardinality(pg_blocking_pids({process})) > 0 AS \"Value\"").SingleAsync();
            for (var i = 0; i < 200 && !await WaitingAsync(); i++) await Task.Delay(50);
            Assert.True(await WaitingAsync());
        }
        await transaction.CommitAsync();
        await refresh;

        Assert.Equal((after, 300d), (Assert.Single(await PowerAsync()).UserId, Assert.Single(await PowerAsync()).Watts[0]));
    }

    /// <summary>A stored recording with one record per second from T0, without working out its power bests.</summary>
    private async Task<Guid> RecordPowerAsync(Guid owner, int from, int seconds, Func<int, int?> watts, StatisticsDbContext? storage = null)
    {
        await using var own = storage is null ? Db() : null;
        var db = storage ?? own!;
        var id = Guid.NewGuid();
        var start = T0.AddTicks(-T0.Ticks % TimeSpan.TicksPerSecond).AddSeconds(from);
        db.Add(new DeviceRecording
        {
            Id = id, UserId = owner, TimeStart = start, TimeEnd = start.AddSeconds(seconds - 1), UploadedAt = time.GetUtcNow().UtcDateTime,
            ContentHash = $"{id:N}{id:N}",
            Data = DeviceRecordingData.From(id, Enumerable.Range(0, seconds)
                .Select(i => new DeviceRecord(start.AddSeconds(i), null, null, null, watts(i), null)).ToList())
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return id;
    }

    private async Task<List<SessionPower>> PowerAsync()
    {
        await using var db = Db();
        return await db.Set<SessionPower>().AsNoTracking().ToListAsync();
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
    public async Task SetBestMultiKeepsOnlyTheFastestWindowAndFollowsAManualInvalidation()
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
                ParentConfig = null!, ParentConfigId = lap.Id, Repetitions = 2, SetBestOnly = true };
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

    [PostgreSqlStatisticsFact]
    public async Task SetBestMultiKeepsTheFastestWindowOfEachSetInOneSession()
    {
        var rider = Guid.NewGuid();
        var lap = await DefineLapAsync();
        MultiStatisticsItemConfig best;
        await using (var db = Db())
        {
            var longItem = new StatisticsItem { Id = Guid.NewGuid(), Name = "3000m", Distance = 3000 };
            best = new MultiStatisticsItemConfig { Id = Guid.NewGuid(), StatisticsItem = longItem, StatisticsItemId = longItem.Id,
                ParentConfig = null!, ParentConfigId = lap.Id, Repetitions = 2, SetBestOnly = true };
            db.Add(best);
            db.Add(StatisticsConfigVersioning.Initial(longItem, best, null, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        // Set 1: laps of 20, 18 and 19 s (windows of 38 and 37 s). No passing for 203 s ends the set, still inside the
        // session. Set 2: laps of 20 and 19 s (one window of 39 s); the window over the break ends in set 2, slower.
        await RecordAsync(rider, 0, 20, 38, 57, 260, 280, 299);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        await using var verify = Db();
        Assert.Single(await verify.Set<RidingSession>().ToListAsync());
        var kept = await verify.Set<StatisticsEntry>().Where(e => e.StatisticsItemConfig.Id == best.Id)
            .OrderBy(e => e.TimeEnd).Select(e => e.Duration).ToListAsync();
        Assert.Equal([TimeSpan.FromSeconds(37), TimeSpan.FromSeconds(39)], kept);

        // A race over set 1's last lap takes its best window off leaderboards; the 38 s window before it ranks instead.
        await using (var db = Db())
        {
            db.Add(new LeaderboardExclusion { Id = Guid.NewGuid(), FacilityId = Facility, Kind = LeaderboardExclusionKind.Race, Reason = "Race",
                StartsAtUtc = T0.AddSeconds(40), EndsAtUtc = T0.AddSeconds(100), CreatedAtUtc = T0, UpdatedAtUtc = T0 });
            StatisticsRecomputeScheduler.All(db, RecomputeReason.Manual, null);
            await db.SaveChangesAsync();
        }
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        await using var raced = Db();
        var marked = await raced.Set<StatisticsEntry>().Where(e => e.StatisticsItemConfig.Id == best.Id)
            .OrderBy(e => e.TimeEnd).Select(e => new { e.Duration, e.LeaderboardExclusion }).ToListAsync();
        Assert.Equal([(38d, LeaderboardExclusionKind.None), (37d, LeaderboardExclusionKind.Race), (39d, LeaderboardExclusionKind.None)],
            marked.Select(e => (e.Duration.TotalSeconds, e.LeaderboardExclusion)));
    }

    [PostgreSqlStatisticsFact]
    public async Task APoorlyReadRecentSessionOfAnOwnedTransponderQueuesOneBatteryWarning()
    {
        var rider = Guid.NewGuid();
        var owner = Guid.NewGuid();
        owners.Periods.Add(new(Guid.NewGuid(), rider, owner, new DateTimeOffset(T0.AddMinutes(-1)), null));
        await DefineLapAsync();
        // 12 passings, 7 poor: 3 low strength, 2 low hits, 1 low battery, 1 with all three flags.
        await RecordFlaggedAsync(rider,
            (0, true, false, false), (20, true, false, false), (40, true, false, false), (60, false, true, false),
            (80, false, true, false), (100, false, false, true), (120, true, true, true), (140, false, false, false),
            (160, false, false, false), (180, false, false, false), (200, false, false, false), (220, false, false, false));
        while ((await StepAsync(Battery())).Outcome != RecomputeStepOutcome.Idle) { }

        TransponderBatteryWarning warning;
        await using (var db = Db())
        {
            warning = await db.Set<TransponderBatteryWarning>().SingleAsync();
            var session = await db.Set<RidingSession>().SingleAsync();
            Assert.Equal((session.Id, rider, owner, Facility), (warning.SessionId, warning.TransponderId, warning.UserId, warning.FacilityId));
            Assert.Equal((12, 7, 4, 3, 2), (warning.Passings, warning.PoorPassings, warning.LowStrengthPassings,
                warning.LowHitsPassings, warning.LowBatteryPassings));
            Assert.Null(warning.DeliveredAtUtc);
        }

        // A full recompute, and a second poor session inside the cooldown, never warn again.
        await RecordFlaggedAsync(rider, Enumerable.Range(0, 12).Select(i => (7200 + i * 20, true, false, false)).ToArray());
        await using (var db = Db())
        {
            StatisticsRecomputeScheduler.All(db, RecomputeReason.Manual, null);
            await db.SaveChangesAsync();
        }
        while ((await StepAsync(Battery())).Outcome != RecomputeStepOutcome.Idle) { }
        await using (var db = Db())
            Assert.Equal(warning.Id, (await db.Set<TransponderBatteryWarning>().SingleAsync()).Id);
    }

    [PostgreSqlStatisticsFact]
    public async Task HalfPoorShortUnownedAndOldSessionsDoNotWarn()
    {
        var (half, few, unowned, old) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var transponder in new[] { half, few, old })
            owners.Periods.Add(new(Guid.NewGuid(), transponder, Guid.NewGuid(), new DateTimeOffset(T0.AddMinutes(-1)), null));
        await DefineLapAsync();
        // Exactly half is not more than half.
        await RecordFlaggedAsync(half, Enumerable.Range(0, 10).Select(i => (i * 20, i % 2 == 0, false, false)).ToArray());
        await RecordFlaggedAsync(few, Enumerable.Range(0, 9).Select(i => (i * 20, true, false, false)).ToArray());
        await RecordFlaggedAsync(unowned, Enumerable.Range(0, 12).Select(i => (i * 20, true, true, true)).ToArray());
        while ((await StepAsync(Battery())).Outcome != RecomputeStepOutcome.Idle) { }
        // The session ended six hours before "now": outside the default three-hour window.
        await RecordFlaggedAsync(old, Enumerable.Range(0, 12).Select(i => (i * 20, true, false, false)).ToArray());
        while ((await StepAsync(new BatteryWarningOptions())).Outcome != RecomputeStepOutcome.Idle) { }

        await using var db = Db();
        Assert.Equal(4, await db.Set<RidingSession>().CountAsync());
        Assert.Empty(await db.Set<TransponderBatteryWarning>().ToListAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task BatteryWarningDeliveryRetriesFailuresAndAbandonsStaleWarnings()
    {
        var (fresh, stale) = (Warning(time.GetUtcNow().UtcDateTime), Warning(time.GetUtcNow().UtcDateTime.AddDays(-2)));
        await using (var db = Db())
        {
            db.AddRange(fresh, stale);
            await db.SaveChangesAsync();
        }
        var sender = new RecordingSender { Failures = 1 };

        Assert.Equal(2, await DeliverAsync(sender));
        await using (var db = Db())
        {
            var failed = await db.Set<TransponderBatteryWarning>().SingleAsync(w => w.Id == fresh.Id);
            Assert.Equal(1, failed.Attempts);
            Assert.NotNull(failed.NotBeforeUtc);
            Assert.Null(failed.DeliveredAtUtc);
            Assert.NotNull((await db.Set<TransponderBatteryWarning>().SingleAsync(w => w.Id == stale.Id)).AbandonedAtUtc);
        }
        Assert.Equal(0, await DeliverAsync(sender)); // backing off

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await DeliverAsync(sender));
        var sent = Assert.Single(sender.Sent);
        Assert.Equal(fresh.Id, sent.Warning.Id);
        Assert.Equal(TimeSpan.FromDays(7), sent.Ends - sent.Starts);
        await using (var db = Db())
            Assert.NotNull((await db.Set<TransponderBatteryWarning>().SingleAsync(w => w.Id == fresh.Id)).DeliveredAtUtc);
        Assert.Equal(0, await DeliverAsync(sender));
    }

    private static TransponderBatteryWarning Warning(DateTime detected) => new()
    {
        Id = Guid.NewGuid(), SessionId = Guid.NewGuid(), TransponderId = Guid.NewGuid(), UserId = Guid.NewGuid(), FacilityId = Facility,
        SessionStartUtc = detected.AddHours(-1), SessionEndUtc = detected, Passings = 20, PoorPassings = 15, LowStrengthPassings = 15,
        DetectedAtUtc = detected
    };

    private async Task<int> DeliverAsync(IBatteryWarningSender sender)
    {
        await using var db = Db();
        return await new BatteryWarningDeliveryService(db, sender, Microsoft.Extensions.Options.Options.Create(new BatteryWarningOptions()),
            NullLogger<BatteryWarningDeliveryService>.Instance, time).DeliverDueAsync(CancellationToken.None);
    }

    private sealed class RecordingSender : IBatteryWarningSender
    {
        public int Failures { get; set; }
        public List<(TransponderBatteryWarning Warning, DateTime Starts, DateTime Ends)> Sent { get; } = [];

        public Task SendAsync(TransponderBatteryWarning warning, DateTime startsAtUtc, DateTime endsAtUtc, CancellationToken cancellationToken)
        {
            if (Failures-- > 0) throw new HttpRequestException("Notifications is down");
            Sent.Add((warning, startsAtUtc, endsAtUtc));
            return Task.CompletedTask;
        }
    }

    /// <summary>Battery warning options with a window wide enough for <see cref="T0"/>, six hours before the test clock.</summary>
    private static BatteryWarningOptions Battery() => new() { RecentWindow = TimeSpan.FromDays(1) };

    private async Task RecordFlaggedAsync(Guid rider, params (int Second, bool LowStrength, bool LowHits, bool LowBattery)[] passings)
    {
        foreach (var passing in passings)
        {
            await using var db = Db();
            await new PassingRecordedHandler(db, new StatisticsRecomputeSignal(), Metrics(), NullLogger<PassingRecordedHandler>.Instance, time)
                .OnHandle(new PassingRecordedV1(Guid.NewGuid(), Installation, FinishLoop, rider, T0.AddSeconds(passing.Second),
                    passing.LowBattery, passing.LowStrength, passing.LowHits), CancellationToken.None);
        }
    }

    [PostgreSqlStatisticsFact]
    public async Task ASportChangeEndsTheSessionAndEachSessionRecordsItsSport()
    {
        await DefineLapAsync();
        var changeAt = Stored(T0.AddSeconds(30));
        source.Sports.Add(new SportVersion { Sport = SportType.TrackCycling, ValidToUtc = changeAt });
        source.Sports.Add(new SportVersion { Sport = SportType.LongTrackSkating, ValidFromUtc = changeAt });
        var rider = Guid.NewGuid();
        await RecordAsync(rider, 0, 20, 40, 60);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        await using var db = Db();
        var sessions = await db.Set<RidingSession>().OrderBy(s => s.TimeStart).ToListAsync();
        Assert.Collection(sessions,
            cycling => Assert.Equal((SportType.TrackCycling, 2, Stored(T0.AddSeconds(20))), (cycling.SportType, cycling.PassingCount, cycling.TimeEnd)),
            skating => Assert.Equal((SportType.LongTrackSkating, 2, Stored(T0.AddSeconds(40))), (skating.SportType, skating.PassingCount, skating.TimeStart)));
        // No lap spans the change: one lap in each session.
        Assert.Equal(2, await db.Set<StatisticsEntry>().CountAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task AnItemForAnotherSportDerivesNoEntriesInTheSession()
    {
        var cycling = await DefineLapAsync(SportType.TrackCycling);
        var skating = await DefineLapAsync(SportType.LongTrackSkating);
        var everySport = await DefineLapAsync();
        var changeAt = Stored(T0.AddSeconds(30));
        source.Sports.Add(new SportVersion { Sport = SportType.TrackCycling, ValidToUtc = changeAt });
        source.Sports.Add(new SportVersion { Sport = SportType.LongTrackSkating, ValidFromUtc = changeAt });
        var rider = Guid.NewGuid();
        await RecordAsync(rider, 0, 20, 40, 60);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        await using var db = Db();
        var entries = await db.Set<StatisticsEntry>().AsNoTracking()
            .OrderBy(e => e.TimeEnd).ThenBy(e => e.StatisticsItemConfigKey)
            .Select(e => new { e.StatisticsItemConfigKey, e.TimeEnd }).ToListAsync();
        var lapEnds = new[] { Stored(T0.AddSeconds(20)), Stored(T0.AddSeconds(60)) };
        Assert.Equal(new[] { cycling.Key, everySport.Key }.Order(),
            entries.Where(e => e.TimeEnd == lapEnds[0]).Select(e => e.StatisticsItemConfigKey).Order());
        Assert.Equal(new[] { skating.Key, everySport.Key }.Order(),
            entries.Where(e => e.TimeEnd == lapEnds[1]).Select(e => e.StatisticsItemConfigKey).Order());
    }

    [PostgreSqlStatisticsFact]
    public async Task AFacilitySessionGapOverrideKeepsLongerPausesInOneSessionWhicheverPassingArrivesLast()
    {
        await DefineLapAsync();
        source.Sports.Add(new SportVersion { Sport = SportType.LongTrackSkating, SessionGap = TimeSpan.FromHours(3) });
        var rider = Guid.NewGuid();
        var later = (int)TimeSpan.FromHours(2).TotalSeconds;
        // The earlier passings are recomputed first, so the later recompute has to widen its cluster to find them.
        await RecordAsync(rider, 0, 20);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        await RecordAsync(rider, later, later + 20);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        await using var db = Db();
        var session = Assert.Single(await db.Set<RidingSession>().ToListAsync());
        Assert.Equal((SportType.LongTrackSkating, TimeSpan.FromHours(3), 4), (session.SportType, session.SessionGap, session.PassingCount));
    }

    [PostgreSqlStatisticsFact]
    public async Task DernyPacingOnlyAppliesInSportsThatUseIt()
    {
        await DefineLapAsync();
        source.Sports.Add(new SportVersion { Sport = SportType.LongTrackSkating });
        var (rider, derny) = (Guid.NewGuid(), Guid.NewGuid());
        await MarkDernyAsync(derny);
        await RecordAsync(rider, 0, 20, 40, 60, 80);
        await RecordAsync(derny, 20, 40, 60);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        await using var db = Db();
        Assert.Empty(await db.Set<DernyPresence>().ToListAsync());
        Assert.DoesNotContain(await PacedLapsAsync(rider), lap => lap.Paced);
        Assert.NotEmpty(await PacedLapsAsync(rider));
    }

    [PostgreSqlStatisticsFact]
    public async Task ASportChangeEvictsTheFacilityHistoryAndMarksItsTranspondersDirty()
    {
        await DefineLapAsync();
        var rider = Guid.NewGuid();
        await RecordAsync(rider, 0, 20);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        source.Sports.Add(new SportVersion { Sport = SportType.InlineSkating });

        await using (var db = Db())
        {
            var history = new StatisticsConfigurationHistory(services.GetRequiredService<HybridCache>(), source);
            await new FacilitySportChangedHandler(db, history, new StatisticsRecomputeSignal(), NullLogger<FacilitySportChangedHandler>.Instance)
                .OnHandle(new FacilitySportChangedV1(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, Facility, null, null),
                    CancellationToken.None);
        }
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }

        await using var verify = Db();
        Assert.Equal(SportType.InlineSkating, Assert.Single(await verify.Set<RidingSession>().ToListAsync()).SportType);
    }

    [PostgreSqlStatisticsFact]
    public async Task EntriesOverlappingADernyOnTrackAreDernyPacedWhicheverPassingsArriveFirst()
    {
        await DefineLapAsync();
        var (rider, derny) = (Guid.NewGuid(), Guid.NewGuid());
        await MarkDernyAsync(derny);
        // The rider's laps are recomputed before the derny's passings arrive: the derny's recompute queues them again.
        await RecordAsync(rider, 0, 20, 40, 60, 80, 100, 120, 140, 160);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        await RecordAsync(derny, 60, 80, 100);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        var late = await PacedLapsAsync(rider);

        await using (var db = Db())
        {
            var presence = Assert.Single(await db.Set<DernyPresence>().ToListAsync());
            Assert.Equal((derny, Facility, Stored(T0.AddSeconds(60)), Stored(T0.AddSeconds(100))),
                (presence.TransponderId, presence.FacilityId, presence.TimeStart, presence.TimeEnd));
        }
        // Laps overlapping [60 s, 100 s] (ends included) are paced; the rest are not.
        Assert.Equal([(40, true), (60, true), (80, true), (100, true), (0, false), (20, false), (120, false), (140, false)],
            late.OrderByDescending(l => l.Paced).ThenBy(l => l.Start).ToList());

        // A full recompute, where the derny may be recomputed before or after the rider, derives the same marks.
        await using (var db = Db())
        {
            await db.Set<StatisticsEntry>().ExecuteDeleteAsync();
            await db.Set<DernyPresence>().ExecuteDeleteAsync();
            StatisticsRecomputeScheduler.All(db, RecomputeReason.Manual, null);
            await db.SaveChangesAsync();
        }
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        Assert.Equal(late.Order(), (await PacedLapsAsync(rider)).Order());
    }

    [PostgreSqlStatisticsFact]
    public async Task ADernyGapEndsItsPeriodAndUnmarkingTheDernyClearsTheMarks()
    {
        await DefineLapAsync();
        var (rider, derny) = (Guid.NewGuid(), Guid.NewGuid());
        await RecordAsync(rider, Enumerable.Range(0, 31).Select(i => i * 20).ToArray());
        // Two periods on track: 0-40 s, then 400-440 s after a gap longer than two minutes.
        await RecordAsync(derny, 0, 20, 40, 400, 420, 440);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        Assert.DoesNotContain(await PacedLapsAsync(rider), lap => lap.Paced);

        await MarkDernyAsync(derny);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        await using (var db = Db())
            Assert.Equal(2, await db.Set<DernyPresence>().CountAsync(p => p.TransponderId == derny));
        Assert.Equal([0, 20, 40, 380, 400, 420, 440],
            (await PacedLapsAsync(rider)).Where(l => l.Paced).Select(l => l.Start).Order().ToList());

        await using (var db = Db())
        {
            await db.Set<DernyTransponder>().ExecuteDeleteAsync();
            StatisticsRecomputeScheduler.Transponder(db, derny, null, null, RecomputeReason.Configuration);
            await db.SaveChangesAsync();
        }
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        await using (var db = Db())
        {
            Assert.Empty(await db.Set<DernyPresence>().ToListAsync());
            Assert.False(await db.Set<StatisticsEntry>().AnyAsync(e => e.DernyPaced));
        }
    }

    [PostgreSqlStatisticsFact]
    public async Task ExcludedPeriodsMarkTheEntriesTheyOverlapUntilTheyAreRemoved()
    {
        await DefineLapAsync();
        var (before, after) = (Guid.NewGuid(), Guid.NewGuid());
        LeaderboardExclusion Period(LeaderboardExclusionKind kind, int from, int to, Guid? facility = null) => new()
        {
            Id = Guid.NewGuid(), FacilityId = facility ?? Facility, Kind = kind, Reason = "Test", StartsAtUtc = T0.AddSeconds(from),
            EndsAtUtc = T0.AddSeconds(to), CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        };
        await RecordAsync(before, 0, 20, 40, 60, 80, 100, 120, 140);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        // A race over [50, 80), a derny session over [70, 105) and another facility's race over everything.
        await using (var db = Db())
        {
            db.AddRange(Period(LeaderboardExclusionKind.Race, 50, 80), Period(LeaderboardExclusionKind.Derny, 70, 105),
                Period(LeaderboardExclusionKind.Race, 0, 200, Guid.NewGuid()));
            StatisticsRecomputeScheduler.Facility(db, Facility, RecomputeReason.Configuration, null, T0, T0.AddMinutes(5));
            await db.SaveChangesAsync();
        }
        // Riders recomputed before and after the periods were saved get the same marks.
        await RecordAsync(after, 0, 20, 40, 60, 80, 100, 120, 140);
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        (int, LeaderboardExclusionKind, bool)[] marked =
        [
            (0, LeaderboardExclusionKind.None, false), (20, LeaderboardExclusionKind.None, false), (40, LeaderboardExclusionKind.Race, false),
            (60, LeaderboardExclusionKind.Race, true), (80, LeaderboardExclusionKind.Derny, true), (100, LeaderboardExclusionKind.Derny, true),
            (120, LeaderboardExclusionKind.None, false)
        ];
        Assert.Equal(marked, await LapsAsync(before));
        Assert.Equal(marked, await LapsAsync(after));

        await using (var db = Db())
        {
            Assert.True(await db.Set<StatisticsEntry>().AllAsync(e => e.IsValid));
            await db.Set<LeaderboardExclusion>().Where(p => p.FacilityId == Facility).ExecuteDeleteAsync();
            StatisticsRecomputeScheduler.Facility(db, Facility, RecomputeReason.Configuration, null, T0, T0.AddMinutes(5));
            await db.SaveChangesAsync();
        }
        while ((await StepAsync()).Outcome != RecomputeStepOutcome.Idle) { }
        Assert.All((await LapsAsync(before)).Concat(await LapsAsync(after)), lap => Assert.Equal((LeaderboardExclusionKind.None, false), (lap.Kind, lap.Paced)));

        async Task<List<(int Start, LeaderboardExclusionKind Kind, bool Paced)>> LapsAsync(Guid rider)
        {
            await using var db = Db();
            return (await db.Set<StatisticsEntry>().Where(e => e.TransponderId == rider).OrderBy(e => e.TimeStart).ToListAsync())
                .Select(e => ((int)Math.Round((e.TimeStart - T0).TotalSeconds), e.LeaderboardExclusion, e.DernyPaced)).ToList();
        }
    }

    /// <summary>Marks the transponder as a derny at <see cref="Facility"/> and queues its history, as the admin endpoint does.</summary>
    private async Task MarkDernyAsync(Guid derny)
    {
        await using var db = Db();
        db.Add(new DernyTransponder { FacilityId = Facility, TransponderId = derny, CreatedAtUtc = DateTime.UtcNow });
        StatisticsRecomputeScheduler.Transponder(db, derny, null, null, RecomputeReason.Configuration);
        await db.SaveChangesAsync();
    }

    /// <summary>The rider's laps as (start second after <see cref="T0"/>, derny-paced).</summary>
    private async Task<List<(int Start, bool Paced)>> PacedLapsAsync(Guid rider)
    {
        await using var db = Db();
        return (await db.Set<StatisticsEntry>().Where(e => e.TransponderId == rider).ToListAsync())
            .Select(e => ((int)Math.Round((e.TimeStart - T0).TotalSeconds), e.DernyPaced)).ToList();
    }

    private async Task<SimpleStatisticsItemConfig> DefineLapAsync(SportType? sport = null)
    {
        await using var db = Db();
        var item = new StatisticsItem { Id = Guid.NewGuid(), Name = $"Lap {sport}", Distance = 250, Sport = sport };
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

    private async Task<RecomputeStepResult> StepAsync(BatteryWarningOptions? battery = null, RecomputeClaimScope? claims = null,
        int chunkPassings = 10_000)
    {
        await using var db = Db();
        var history = new StatisticsConfigurationHistory(services.GetRequiredService<HybridCache>(), source);
        await history.EvictAsync([Installation, .. source.Assignments.Keys], [Facility]);
        return await new StatisticsRecomputeService(db, history, new StatisticsOwnershipService(db, owners),
            Microsoft.Extensions.Options.Options.Create(new StatisticsRecomputeOptions { Claims = claims, ChunkPassings = chunkPassings }),
            Microsoft.Extensions.Options.Options.Create(new RiderLiveOptions()), hints,
            Metrics(), log, time,
            battery is null ? null : new BatteryWarningDetector(db, Microsoft.Extensions.Options.Options.Create(battery)), events)
            .ProcessNextAsync(CancellationToken.None);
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
        public List<SportVersion> Sports { get; } = [];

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
                Sports = Sports,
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

    private sealed class RecordingEvents : VeloTime.Module.Statistics.Messaging.IStatisticsEventPublisher
    {
        public List<RidingSessionChangedV1> Published { get; } = [];

        public Task EnqueueAsync(IReadOnlyList<RidingSessionChangedV1> events, CancellationToken cancellationToken)
        {
            Published.AddRange(events);
            return Task.CompletedTask;
        }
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

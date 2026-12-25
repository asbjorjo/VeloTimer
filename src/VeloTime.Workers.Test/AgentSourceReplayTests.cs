using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using VeloTime.Agent.Capabilities;
using VeloTime.Agent.Dummy;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Control;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Model;
using VeloTime.Agent.Replay;
using VeloTime.Agent.Service;
using VeloTime.Agent.Storage;

namespace VeloTime.Workers.Test;

public sealed class AgentSourceReplayTests : IAsyncDisposable
{
    private static readonly DateTime T0 = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly ServiceProvider provider;
    private readonly WorkerHandlerTests.RecordingMessageBus recorder;
    private readonly AgentReplayTests.FakeBacklog backlog = new();
    private readonly FakeSource source = new();
    private readonly ReplayOptions options = new() { ChunkSize = 2, ChunkPause = TimeSpan.Zero, ProgressInterval = TimeSpan.Zero };

    public AgentSourceReplayTests()
    {
        connection.Open();
        var (bus, recording) = WorkerHandlerTests.RecordingMessageBus.Create();
        recorder = recording;
        var services = new ServiceCollection();
        services.AddMetrics();
        services.AddLogging();
        services.AddDbContextFactory<AgentDbContext>(o => o.UseSqlite(connection));
        services.AddSingleton(bus);
        services.AddSingleton<VeloTime.Agent.Metrics>();
        services.AddScoped<MessagingService>();
        services.AddSingleton(Options.Create(options));
        services.AddSingleton<IOptionsMonitor<ReplayOptions>>(new FixedOptionsMonitor<ReplayOptions>(options));
        services.AddSingleton<AgentStoreReplayCapabilityProvider>();
        services.AddSingleton<SourceReplayCapabilityProvider>();
        services.AddSingleton<IPassingReplaySource>(source);
        services.AddSingleton<IOutboxBacklog>(backlog);
        services.AddSingleton<AgentPauseState>();
        services.AddSingleton<PassingReplayService>();
        provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AgentDbContext>().Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync();
        await connection.DisposeAsync();
    }

    private PassingReplayService Replays => provider.GetRequiredService<PassingReplayService>();

    private static Passing At(double minutes, string loop = "loop-1", string transponder = "106187718") => new()
    {
        Id = VeloTime.Agent.Identity.PassingId.Create("Test", transponder, loop, minutes.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        Time = T0.AddMinutes(minutes),
        TransponderType = TransponderTypes.MylapsProChip,
        TransponderId = transponder,
        LoopId = loop
    };

    private static ReplayPassingsCommandV1 Command(DateTime from, DateTime to, IReadOnlyList<string>? loops = null) =>
        new(Guid.NewGuid(), "agent", PassingReplayModes.Source, from, to, loops, DateTime.UtcNow.AddMinutes(15));

    private List<PassingObservedV1> Replayed(Guid requestId) => recorder.Published
        .Where(m => m.Payload is PassingObservedV1 && Equals(m.Headers?[AgentControl.ReplayRequestIdHeader], requestId.ToString()))
        .Select(m => (PassingObservedV1)m.Payload!).ToList();

    private List<PassingReplayStatusV1> Statuses(Guid requestId) =>
        recorder.Published.Select(m => m.Payload).OfType<PassingReplayStatusV1>().Where(s => s.RequestId == requestId).ToList();

    private async Task<int> StoredCountAsync()
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AgentDbContext>().Set<Passing>().CountAsync();
    }

    [Fact]
    public async Task SourceReplay_PublishesEveryPassingReadAndStoresTheMissingOnes()
    {
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync([At(1)], CancellationToken.None);
        recorder.Published.Clear();
        // The source also returns a passing outside the range; the replay drops it.
        source.Passings = [At(0), At(1), At(2), At(3), At(4), At(9)];
        var command = Command(T0, T0.AddMinutes(5));

        await Replays.RunAsync((await Replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None);

        Assert.Equal(Enumerable.Range(0, 5).Select(m => T0.AddMinutes(m)), Replayed(command.RequestId).Select(p => p.Time));
        var last = Statuses(command.RequestId)[^1];
        Assert.Equal((PassingReplayStates.Completed, 5, 5, 4), (last.State, last.Read, last.Published, last.NewInAgentStore));
        Assert.Equal(5, await StoredCountAsync());
        Assert.Equal(new PassingReplayRange(T0, T0.AddMinutes(5), null), Assert.Single(source.Ranges));
    }

    [Fact]
    public async Task SourceReplay_CountsRecordsTheAgentRejected()
    {
        source.Items = [At(0), PassingReplayItem.Reject("no passing number"), At(1), PassingReplayItem.Reject("no passing number"),
            PassingReplayItem.Reject("no RTC offset"), At(2)];
        var command = Command(T0, T0.AddMinutes(5));

        await Replays.RunAsync((await Replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None);

        Assert.Equal(3, Replayed(command.RequestId).Count);
        var last = Statuses(command.RequestId)[^1];
        Assert.Equal((PassingReplayStates.Completed, 3, 3, 3), (last.State, last.Read, last.Published, last.Rejected));
        Assert.Equal([new PassingReplayRejectReasonV1("no passing number", 2), new PassingReplayRejectReasonV1("no RTC offset", 1)],
            last.RejectReasons!);
        await using var scope = provider.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AgentDbContext>().Set<ReplayRequest>().SingleAsync();
        Assert.Equal(3, stored.Rejected);
        Assert.Equal(new Dictionary<string, int> { ["no passing number"] = 2, ["no RTC offset"] = 1 }, stored.RejectReasons);
    }

    [Fact]
    public void RejectReasons_AreBoundedAndCut()
    {
        var request = new ReplayRequest { RequestId = Guid.NewGuid(), Mode = PassingReplayModes.Source, State = PassingReplayStates.Running };
        request.AddRejects(Enumerable.Range(0, 30).Select(i => KeyValuePair.Create($"reason {i:00}", 30 - i)));
        request.AddRejects([KeyValuePair.Create(new string('x', 500), 1), KeyValuePair.Create("reason 00", 5), KeyValuePair.Create(" ", 2)]);

        Assert.Equal(PassingReplayRejectReasonV1.MaxReasons, request.RejectReasons.Count);
        Assert.Equal(35, request.RejectReasons["reason 00"]);
        // reasons 19..29 (11 down to 1, sum 66), the long one (1) and the blank one ("unknown", 2) do not fit.
        Assert.Equal(66 + 1 + 2, request.RejectReasons[PassingReplayRejectReasonV1.OtherReason]);
        var list = request.RejectReasonList();
        Assert.Equal(("Other reasons", 69), (list[0].Reason, list[0].Count));
        Assert.Equal(("reason 00", 35), (list[1].Reason, list[1].Count));
        Assert.All(list, r => Assert.True(r.Reason.Length <= PassingReplayRejectReasonV1.MaxReasonLength));
    }

    [Fact]
    public async Task SourceReplay_SourceLostDuringTheRead_PublishesWhatWasReadAndFailsAsSourceUnavailable()
    {
        source.Passings = [At(0), At(1), At(2)];
        source.ThrowAfter = new PassingReplaySourceUnavailableException("decoder connection closed");
        var command = Command(T0, T0.AddMinutes(5));

        await Replays.RunAsync((await Replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None);

        Assert.Equal(3, Replayed(command.RequestId).Count);
        var last = Statuses(command.RequestId)[^1];
        Assert.Equal((PassingReplayStates.Failed, PassingReplayFailureReasons.SourceUnavailable, 3), (last.State, last.Reason, last.Published));
        Assert.False(Replays.IsBusy);
    }

    [Fact]
    public async Task SourceReplay_SourceUnavailableBeforeTheRead_FailsAsSourceUnavailable()
    {
        source.ThrowAtStart = new PassingReplaySourceUnavailableException();
        var command = Command(T0, T0.AddMinutes(5));

        await Replays.RunAsync((await Replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None);

        var last = Statuses(command.RequestId)[^1];
        Assert.Equal((PassingReplayStates.Failed, PassingReplayFailureReasons.SourceUnavailable, 0), (last.State, last.Reason, last.Published));
    }

    [Fact]
    public async Task SourceReplay_OtherSourceError_PublishesWhatWasReadAndFailsWithItsMessage()
    {
        source.Passings = [At(0), At(1), At(2)];
        source.ThrowAfter = new InvalidDataException("bad record");
        var command = Command(T0, T0.AddMinutes(5));

        await Replays.RunAsync((await Replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None);

        Assert.Equal(3, Replayed(command.RequestId).Count);
        var last = Statuses(command.RequestId)[^1];
        Assert.Equal((PassingReplayStates.Failed, "bad record"), (last.State, last.Reason));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceReplay_SourceThatNeverEnds_IsStoppedAtTheMaximumDurationAsTimeout(bool ignoresCancellation)
    {
        options.SourceMaxDuration = TimeSpan.FromMilliseconds(300);
        source.Passings = [At(0), At(1), At(2)];
        source.NeverEnds = !ignoresCancellation;
        source.IgnoresCancellation = ignoresCancellation;
        var command = Command(T0, T0.AddMinutes(5));

        await Replays.RunAsync((await Replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, Replayed(command.RequestId).Count);
        var last = Statuses(command.RequestId)[^1];
        Assert.Equal((PassingReplayStates.Failed, PassingReplayFailureReasons.Timeout, 3), (last.State, last.Reason, last.Published));
        Assert.False(Replays.IsBusy);
    }

    [Fact]
    public async Task SourceReplay_ShutdownDuringAHangingRead_LeavesTheReplayRunning()
    {
        source.Passings = [At(0)];
        source.NeverEnds = true;
        var command = Command(T0, T0.AddMinutes(5));
        var accepted = (await Replays.AcceptAsync(command, CancellationToken.None))!;
        // Shut down once the read hangs. A fixed 200ms timer could fire before the replay had
        // even started on a busy runner, leaving it Accepted rather than Running.
        using var shutdown = new CancellationTokenSource();
        var run = Replays.RunAsync(accepted, shutdown.Token);
        await source.Hanging.Task.WaitAsync(TimeSpan.FromSeconds(10));
        shutdown.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        await using var scope = provider.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AgentDbContext>().Set<ReplayRequest>().SingleAsync();
        Assert.Equal(PassingReplayStates.Running, stored.State);
    }

    [Fact]
    public async Task SourceReplay_PassesTheLoopFilterAndDropsOtherLoops()
    {
        source.Passings = [At(0, "loop-1"), At(1, "loop-2"), At(2, "loop-3")];
        var command = Command(T0, T0.AddMinutes(5), loops: ["loop-2"]);

        await Replays.RunAsync((await Replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None);

        Assert.Equal(["loop-2"], Replayed(command.RequestId).Select(p => p.LoopId));
        Assert.Equal(["loop-2"], source.Ranges.Single().LoopIds!);
    }

    private static PassingReplayCapability PerLoop(bool loopFilter, params PassingReplayLoopCapability[] loops) =>
        new(PassingReplayModes.Source, null, null, loopFilter, loops);

    [Fact]
    public async Task Agent_ChecksEveryLoopTheRequestCovers()
    {
        // loop-1 remembers ten days, loop-2 two days, and the decoder behind loop-3 is away.
        source.Capability = PerLoop(true, new("loop-1", true, T0.AddDays(-10)), new("loop-2", true, T0.AddDays(-2)), new("loop-3", false));
        async Task<string?> Reason(double fromDays, double toDays, params string[] loops)
        {
            var command = Command(T0.AddDays(fromDays), T0.AddDays(toDays), loops.Length == 0 ? null : loops);
            if (await Replays.AcceptAsync(command, CancellationToken.None) is { } accepted)
                await Replays.RunAsync(accepted, CancellationToken.None);
            return Statuses(command.RequestId)[0].Reason;
        }

        Assert.Equal(PassingReplayRejectionReasons.LoopUnavailable, await Reason(-1, 0));
        Assert.Equal(PassingReplayRejectionReasons.LoopUnavailable, await Reason(-1, 0, "loop-1", "loop-3"));
        Assert.Null(await Reason(-1, 0, "loop-1", "loop-2"));
        Assert.Null(await Reason(-2, 0, "loop-1", "loop-2"));
        // Several loops must all cover the whole window; one loop may be cut short but must have something left.
        Assert.Equal(PassingReplayRejectionReasons.LoopsNotCovered, await Reason(-3, 0, "loop-1", "loop-2"));
        Assert.Null(await Reason(-3, 0, "loop-1"));
        Assert.Null(await Reason(-3, 0, "loop-2"));
        Assert.Equal(PassingReplayRejectionReasons.OutOfRetention, await Reason(-4, -3, "loop-2"));

        // Naming no loops asks for all of them.
        source.Capability = PerLoop(true, new("loop-1", true, T0.AddDays(-10)), new("loop-2", true, T0.AddDays(-2)));
        Assert.Null(await Reason(-1, 0));
        Assert.Equal(PassingReplayRejectionReasons.LoopsNotCovered, await Reason(-3, 0));

        // One reported loop: naming it, or none, asks for one loop. A loop the agent did not list cannot be replayed.
        source.Capability = PerLoop(true, new PassingReplayLoopCapability("loop-1", true, T0.AddDays(-2)));
        Assert.Null(await Reason(-3, 0));
        Assert.Null(await Reason(-3, 0, "loop-1", "loop-1"));
        Assert.Equal(PassingReplayRejectionReasons.LoopUnavailable, await Reason(-3, 0, "loop-1", "loop-2"));
        Assert.Equal(PassingReplayRejectionReasons.LoopUnavailable, await Reason(-1, 0, "loop-2"));

        // A loop that is away may still have what the others no longer do.
        source.Capability = PerLoop(true, new("loop-1", true, T0.AddDays(-5)), new("loop-3", false, T0.AddDays(-9)));
        Assert.Equal(PassingReplayRejectionReasons.LoopUnavailable, await Reason(-7, -6, "loop-3"));

        // Without a list the mode's oldest time is that of every loop.
        source.Capability = new PassingReplayCapability(PassingReplayModes.Source, T0.AddDays(-2), null, true);
        Assert.Equal(PassingReplayRejectionReasons.LoopsNotCovered, await Reason(-3, 0));
        Assert.Equal(PassingReplayRejectionReasons.LoopsNotCovered, await Reason(-3, 0, "loop-1", "loop-2"));
        Assert.Null(await Reason(-3, 0, "loop-1"));
        Assert.False(Replays.IsBusy);
    }

    [Fact]
    public void SourceCapability_StaysAdvertisedWhileAnyLoopCanBeReplayed()
    {
        var advertised = provider.GetRequiredService<SourceReplayCapabilityProvider>();

        source.Capability = PerLoop(true, new("loop-1", true, T0.AddDays(-2)), new("loop-2", true, T0.AddDays(-5)), new("loop-3", false, T0.AddDays(-9)));
        Assert.Equal(T0.AddDays(-5), advertised.Describe()!.OldestAvailableUtc);
        Assert.Equal([true, true, false], advertised.Describe()!.Loops!.Select(l => l.Available));

        // A loop without its own time has the mode's; if that is unknown too, so is the mode's oldest time.
        source.Capability = PerLoop(true, new("loop-1", true, T0.AddDays(-2)), new("loop-2", true));
        Assert.Null(advertised.Describe()!.OldestAvailableUtc);
        source.Capability = source.Capability with { OldestAvailableUtc = T0.AddDays(-1) };
        Assert.Equal(T0.AddDays(-2), advertised.Describe()!.OldestAvailableUtc);
        Assert.Equal([T0.AddDays(-2), T0.AddDays(-1)], advertised.Describe()!.Loops!.Select(l => l.OldestAvailableUtc!.Value));

        source.Capability = PerLoop(true, new("loop-1", false), new("loop-2", false));
        Assert.Null(advertised.Describe());
        // Without a loop filter no request could leave the unavailable loop out.
        source.Capability = PerLoop(false, new("loop-1", true), new("loop-2", false));
        Assert.Null(advertised.Describe());
        source.Capability = PerLoop(false, new("loop-1", true), new("loop-2", true));
        Assert.NotNull(advertised.Describe());
    }

    [Fact]
    public async Task Agent_ChecksSourceRequestsAgainstWhatTheSourceReportsNow()
    {
        source.Capability = new PassingReplayCapability(PassingReplayModes.Source, T0.AddDays(-1), TimeSpan.FromDays(1), false);
        async Task<string?> Reason(ReplayPassingsCommandV1 command)
        {
            await Replays.AcceptAsync(command, CancellationToken.None);
            return Statuses(command.RequestId).Single().Reason;
        }

        Assert.Equal(PassingReplayRejectionReasons.RangeTooLong, await Reason(Command(T0, T0.AddDays(2))));
        Assert.Equal(PassingReplayRejectionReasons.OutOfRetention, await Reason(Command(T0.AddDays(-2), T0.AddDays(-1))));
        Assert.Equal(PassingReplayRejectionReasons.LoopFilterUnsupported, await Reason(Command(T0, T0.AddHours(1), ["loop-1"])));
        provider.GetRequiredService<AgentPauseState>().Pause();
        Assert.Equal(PassingReplayRejectionReasons.Paused, await Reason(Command(T0, T0.AddHours(1))));
        provider.GetRequiredService<AgentPauseState>().Resume();
        source.Capability = null;
        Assert.Equal(PassingReplayRejectionReasons.SourceUnavailable, await Reason(Command(T0, T0.AddHours(1))));
        Assert.False(Replays.IsBusy);

        // A long-history source reports no range limit: ten years in one request is fine.
        source.Capability = new PassingReplayCapability(PassingReplayModes.Source, T0.AddYears(-10), null, true);
        Assert.NotNull(await Replays.AcceptAsync(Command(T0.AddYears(-10), T0), CancellationToken.None));
    }

    [Fact]
    public async Task OrderedSource_ResumesAfterItsCheckpointWithoutResendingOrRecounting()
    {
        source.ReadsInTimeOrder = true;
        // Two passings share minute 2: they stay in one chunk, so the checkpoint never splits them.
        source.Passings = [At(0), At(1), At(2, "loop-1"), At(2, "loop-2"), At(3), At(4)];
        var command = Command(T0, T0.AddMinutes(5));
        var accepted = (await Replays.AcceptAsync(command, CancellationToken.None))!;
        using var cancelled = new CancellationTokenSource();
        var checks = 0;
        backlog.OnCheck = () => { if (++checks == 2) cancelled.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Replays.RunAsync(accepted, cancelled.Token));
        backlog.OnCheck = null;
        Assert.Equal(2, Replayed(command.RequestId).Count);

        var restarted = ActivatorUtilities.CreateInstance<PassingReplayService>(provider);
        var interrupted = Assert.Single(await restarted.ReserveInterruptedAsync(CancellationToken.None));
        Assert.Equal(T0.AddMinutes(1), DateTime.SpecifyKind(interrupted.CheckpointTime!.Value, DateTimeKind.Utc));
        recorder.Published.Clear();
        await restarted.RunAsync(interrupted, CancellationToken.None);

        Assert.Equal([T0.AddMinutes(2), T0.AddMinutes(2), T0.AddMinutes(3), T0.AddMinutes(4)],
            Replayed(command.RequestId).Select(p => p.Time));
        Assert.Equal(T0.AddMinutes(1).AddTicks(1), source.Ranges[^1].FromUtc);
        var last = Statuses(command.RequestId)[^1];
        Assert.Equal((PassingReplayStates.Completed, 6, 6, 6), (last.State, last.Read, last.Published, last.NewInAgentStore));
    }

    [Fact]
    public async Task UnorderedSource_StartsAgainFromTheBeginningAfterARestart()
    {
        source.Passings = [At(3), At(0), At(4), At(1)];
        var command = Command(T0, T0.AddMinutes(5));
        var accepted = (await Replays.AcceptAsync(command, CancellationToken.None))!;
        using var cancelled = new CancellationTokenSource();
        var checks = 0;
        backlog.OnCheck = () => { if (++checks == 2) cancelled.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Replays.RunAsync(accepted, cancelled.Token));
        backlog.OnCheck = null;

        var restarted = ActivatorUtilities.CreateInstance<PassingReplayService>(provider);
        var interrupted = Assert.Single(await restarted.ReserveInterruptedAsync(CancellationToken.None));
        Assert.Null(interrupted.CheckpointTime);
        recorder.Published.Clear();
        await restarted.RunAsync(interrupted, CancellationToken.None);

        Assert.Equal(4, Replayed(command.RequestId).Count);
        Assert.Equal(T0, source.Ranges[^1].FromUtc);
        var last = Statuses(command.RequestId)[^1];
        // Counts start over too, so they describe this run; the first run's passings were already stored.
        Assert.Equal((4, 4, 2), (last.Read, last.Published, last.NewInAgentStore));
    }

    [Fact]
    public async Task SourceThatBreaksItsOrderPromise_DropsTheCheckpoint()
    {
        source.ReadsInTimeOrder = true;
        source.Passings = [At(0), At(1), At(2), At(0.5), At(3)];
        var command = Command(T0, T0.AddMinutes(5));

        await Replays.RunAsync((await Replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None);

        Assert.Equal(5, Replayed(command.RequestId).Count);
        await using var scope = provider.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AgentDbContext>().Set<ReplayRequest>().SingleAsync();
        Assert.Null(stored.CheckpointTime);
    }

    [Fact]
    public async Task SourceCapability_FollowsTheSourceAndForwardsItsChanges()
    {
        var capability = provider.GetRequiredService<SourceReplayCapabilityProvider>();
        source.Capability = new PassingReplayCapability("anything", T0, null, true);
        var listed = Assert.Single(await capability.GetCapabilitiesAsync(CancellationToken.None));
        Assert.Equal((AgentCapabilities.PassingReplay, PassingReplayModes.Source), (listed.Name, listed.PassingReplay!.Mode));
        Assert.Null(listed.PassingReplay.MaxRange);

        var changes = 0;
        IAgentCapabilityProvider asProvider = capability;
        asProvider.CapabilityChanged += (_, _) => changes++;
        source.RaiseChanged();
        Assert.Equal(1, changes);

        source.Capability = null;
        Assert.Empty(await capability.GetCapabilitiesAsync(CancellationToken.None));

        var none = new SourceReplayCapabilityProvider(new ServiceCollection().BuildServiceProvider());
        Assert.Empty(await none.GetCapabilitiesAsync(CancellationToken.None));
    }

    [Fact]
    public void DummySchedule_IsDeterministicOrderedAndSplitsCleanly()
    {
        var all = DummySchedule.Between(T0, T0.AddHours(2)).ToList();
        var split = DummySchedule.Between(T0, T0.AddMinutes(47)).Concat(DummySchedule.Between(T0.AddMinutes(47), T0.AddHours(2))).ToList();

        Assert.NotEmpty(all);
        Assert.Equal(all.Select(p => (p.Id, p.Time, p.Strength, p.Hits)), split.Select(p => (p.Id, p.Time, p.Strength, p.Hits)));
        Assert.Equal(all.Select(p => p.Time).Order(), all.Select(p => p.Time));
        Assert.Equal(all.Count, all.Select(p => p.Id).Distinct().Count());
        Assert.All(all, p => Assert.True(p.Time >= T0 && p.Time < T0.AddHours(2)));
        Assert.Equal(DummySchedule.Transponders.Order(), all.Select(p => p.TransponderId).Distinct().Order());
    }

    [Fact]
    public void DummySchedule_SkatingProfileLapsTheOvalLoopsInOrder()
    {
        var skating = DummyProfile.For("Skating");
        var all = DummySchedule.Between(T0, T0.AddHours(1), skating).ToList();

        Assert.Equal(["oval-0", "oval-1", "oval-2", "oval-3"], all.Select(p => p.LoopId).Distinct().Order());
        Assert.Empty(all.Select(p => p.TransponderId).Intersect(DummySchedule.Transponders));
        // The fastest skater passes the finish every 30 s (give or take the jitter), a quarter lap between loops.
        var fastest = all.Where(p => p.TransponderId == skating.Transponders[0]).ToList();
        var finishes = fastest.Where(p => p.LoopId == "oval-0").Select(p => p.Time).ToList();
        // Laps within a stint; the 20 minute break each hour is the one longer gap.
        var gaps = finishes.Zip(finishes.Skip(1), (a, b) => (b - a).TotalSeconds).ToList();
        Assert.All(gaps.Where(g => g < 600), g => Assert.InRange(g, 29, 31));
        Assert.True(gaps.Count(g => g >= 600) <= 1);
        Assert.Equal(["oval-0", "oval-1", "oval-2", "oval-3", "oval-0"],
            fastest.SkipWhile(p => p.LoopId != "oval-0").Take(5).Select(p => p.LoopId));
        Assert.Throws<InvalidOperationException>(() => DummyProfile.For("Curling"));
    }

    [Fact]
    public async Task DummySource_StopsAtTheCurrentTimeAndHonoursTheLoopFilter()
    {
        var clock = new FixedClock(T0.AddMinutes(30));
        var dummy = new DummyReplaySource(Options.Create(new DummyReplaySourceOptions { Retention = TimeSpan.FromDays(7) }), clock);

        var read = new List<Passing>();
        await foreach (var passing in dummy.ReadAsync(new PassingReplayRange(T0, T0.AddHours(1), ["dummy-loop-2"]), CancellationToken.None))
            read.Add(passing.Passing!);

        Assert.NotEmpty(read);
        Assert.All(read, p => Assert.True(p.LoopId == "dummy-loop-2" && p.Time < T0.AddMinutes(30)));
        Assert.True(((IPassingReplaySource)dummy).ReadsInTimeOrder);
        var describe = dummy.Describe()!;
        Assert.Equal((PassingReplayModes.Source, T0.AddMinutes(30).AddDays(-7), (TimeSpan?)null), (describe.Mode, describe.OldestAvailableUtc, describe.MaxRange));
    }

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    private sealed class FakeSource : IPassingReplaySource
    {
        public List<PassingReplayItem> Items { get; set; } = [];
        public List<Passing> Passings { set => Items = [.. value.Select(p => (PassingReplayItem)p)]; }
        /// <summary>Thrown by ReadAsync itself, before enumeration starts.</summary>
        public Exception? ThrowAtStart { get; set; }
        /// <summary>Thrown after the items.</summary>
        public Exception? ThrowAfter { get; set; }
        /// <summary>After the items, wait for cancellation instead of ending (a source with no end signal).</summary>
        public bool NeverEnds { get; set; }
        /// <summary>Completes when a <see cref="NeverEnds"/> read has delivered its items and starts to hang.</summary>
        public TaskCompletionSource Hanging { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>After the items, hang and ignore the token (a buggy source).</summary>
        public bool IgnoresCancellation { get; set; }
        public List<PassingReplayRange> Ranges { get; } = [];
        public bool ReadsInTimeOrder { get; set; }
        public PassingReplayCapability? Capability { get; set; } =
            new(PassingReplayModes.Source, null, null, SupportsLoopFilter: true);

        public PassingReplayCapability? Describe() => Capability;

        public IAsyncEnumerable<PassingReplayItem> ReadAsync(PassingReplayRange range, CancellationToken cancellationToken)
        {
            if (ThrowAtStart is { } exception) throw exception;
            return Read(range, cancellationToken);
        }

        private async IAsyncEnumerable<PassingReplayItem> Read(PassingReplayRange range, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Ranges.Add(range);
            foreach (var item in Items)
            {
                // Out of range on purpose for some tests; the replay must drop them.
                if (item.Passing is { } passing && passing.Time < range.FromUtc) continue;
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }
            if (ThrowAfter is { } exception) throw exception;
            if (NeverEnds)
            {
                Hanging.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            if (IgnoresCancellation) await new TaskCompletionSource().Task;
            await Task.CompletedTask;
        }

        public void RaiseChanged() => CapabilityChanged?.Invoke(this, EventArgs.Empty);

        public event EventHandler? CapabilityChanged;
    }
}

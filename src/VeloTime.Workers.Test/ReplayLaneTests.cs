using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Common.Operations;
using VeloTime.Module.Timing.Messaging;

namespace VeloTime.Workers.Test;

/// <summary>The replay lane's settings and Timing outbox back-pressure (production cluster plan, Part 3).</summary>
public sealed class ReplayLaneTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void LaneSettings_DefaultToLive()
    {
        var lane = ProcessorLaneSettings.From(Config(), "Timing:Processor");
        Assert.Equal(new ProcessorLaneSettings(ProcessorMode.Live, 4, 0), lane);
        Assert.False(lane.IsReplay);
    }

    [Fact]
    public void LaneSettings_ReadReplayModeAndLimits()
    {
        var lane = ProcessorLaneSettings.From(Config(("Statistics:Processor:Mode", "replay"),
            ("Statistics:Processor:ReplayConsumers", "8"), ("Statistics:Processor:ReplayPrefetch", "0")), "Statistics:Processor");
        Assert.Equal(new ProcessorLaneSettings(ProcessorMode.Replay, 8, 0), lane);
        Assert.True(lane.IsReplay);
    }

    [Theory]
    [InlineData("Mode", "Backfill")]
    [InlineData("ReplayConsumers", "0")]
    [InlineData("ReplayPrefetch", "-1")]
    public void LaneSettings_RejectInvalidValues(string key, string value) =>
        Assert.Throws<InvalidOperationException>(() => ProcessorLaneSettings.From(Config(($"Timing:Processor:{key}", value)), "Timing:Processor"));

    [Fact]
    public async Task BackPressure_PassesWhileTheOutboxIsWithinTheLimit()
    {
        var backlog = new Backlog(500);
        var pressure = BackPressure(backlog);

        await pressure.WaitAsync(CancellationToken.None);
        await pressure.WaitAsync(CancellationToken.None);

        Assert.Equal([501], backlog.Limits); // Bounded count, and reused within the check interval.
    }

    [Fact]
    public async Task BackPressure_WaitsUntilTheOutboxDrains()
    {
        var backlog = new Backlog(11, 10);
        var pressure = BackPressure(backlog, ("Timing:Replay:MaxPendingOutbox", "10"));

        await pressure.WaitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([11, 11], backlog.Limits);
    }

    [Fact]
    public async Task BackPressure_StopsWaitingWhenCancelled()
    {
        var pressure = BackPressure(new Backlog(501));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pressure.WaitAsync(cancellation.Token));
    }

    internal static TimingReplayBackPressure BackPressure(ITimingOutboxBacklog backlog, params (string Key, string Value)[] settings) =>
        new(backlog, Config(settings), NullLogger<TimingReplayBackPressure>.Instance);

    internal sealed class Backlog(params int[] pending) : ITimingOutboxBacklog
    {
        public List<int> Limits { get; } = [];

        public Task<int> PendingAsync(int limit, CancellationToken cancellationToken)
        {
            Limits.Add(limit);
            return Task.FromResult(Math.Min(limit, pending[Math.Min(Limits.Count - 1, pending.Length - 1)]));
        }
    }
}

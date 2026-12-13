using Microsoft.Extensions.Configuration;

namespace VeloTime.Module.Common.Operations;

/// <summary>Which traffic a processor host consumes (docs/production-cluster-plan.md Part 3).</summary>
public enum ProcessorMode
{
    /// <summary>Live passings on the session-enabled subscriptions, plus every other event the processor handles.</summary>
    Live,

    /// <summary>Only replayed passings, from the replay subscription, without sessions.</summary>
    Replay
}

/// <summary>
/// Processor lane settings from <c>{Module}:Processor</c>: <c>Mode</c> (<see cref="ProcessorMode.Live"/> by default) and,
/// for <see cref="ProcessorMode.Replay"/>, <c>ReplayConsumers</c> (concurrent replay messages, default 4) and
/// <c>ReplayPrefetch</c> (messages fetched ahead, default 0).
/// </summary>
public sealed record ProcessorLaneSettings(ProcessorMode Mode, int ReplayConsumers, int ReplayPrefetch)
{
    public const int DefaultReplayConsumers = 4;
    // Prefetched messages are locked but not renewed, so a wait on back-pressure could expire them; off by default.
    public const int DefaultReplayPrefetch = 0;

    /// <summary>How long a replay consumer keeps renewing the lock of a message it holds.</summary>
    public static readonly TimeSpan ReplayLockRenewal = TimeSpan.FromMinutes(30);

    public bool IsReplay => Mode == ProcessorMode.Replay;

    public static ProcessorLaneSettings From(IConfiguration configuration, string section)
    {
        var lane = configuration.GetSection(section);
        var modeText = lane["Mode"];
        var mode = ProcessorMode.Live;
        if (!string.IsNullOrWhiteSpace(modeText) && !Enum.TryParse(modeText, ignoreCase: true, out mode))
            throw new InvalidOperationException($"{section}:Mode must be Live or Replay, not '{modeText}'.");
        var consumers = lane.GetValue("ReplayConsumers", DefaultReplayConsumers);
        var prefetch = lane.GetValue("ReplayPrefetch", DefaultReplayPrefetch);
        if (consumers is < 1 or > 64)
            throw new InvalidOperationException($"{section}:ReplayConsumers must be between 1 and 64.");
        if (prefetch is < 0 or > 1000)
            throw new InvalidOperationException($"{section}:ReplayPrefetch must be between 0 and 1000.");
        return new(mode, consumers, prefetch);
    }
}

using System.ComponentModel.DataAnnotations;
using VeloTime.Agent.Configuration;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Options;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Model;
using VeloTime.Agent.Replay;

namespace VeloTime.Agent.Dummy;

/// <summary>Settings for the dummy's fake timing source, bound from <c>Dummy:ReplaySource</c>.</summary>
internal sealed class DummyReplaySourceOptions
{
    public const string Section = "Dummy:ReplaySource";

    /// <summary>Register the fake source, so the dummy advertises <c>Source</c> replays. Off by default.</summary>
    [Display(Name = "Fake source", Description = "Advertise source replays from the dummy's timetable.")]
    [RestartRequired]
    public bool Enabled { get; set; }

    /// <summary>How far back the fake decoder "remembers" passings.</summary>
    [Display(Name = "Retention", Description = "How far back the fake decoder remembers passings.")]
    [RestartRequired]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>Longest range per request; unset for no limit, like a database-backed source.</summary>
    [Display(Name = "Max range", Description = "Longest range per request; unset for no limit.")]
    [RestartRequired]
    public TimeSpan? MaxRange { get; set; }
}

/// <summary>
/// A <c>Source</c> replay over <see cref="DummySchedule"/>: it regenerates the passings the dummy would have sent live,
/// including for periods the dummy was not running. Nothing after the current time is returned.
/// </summary>
internal sealed class DummyReplaySource(IOptions<DummyReplaySourceOptions> options, TimeProvider? timeProvider = null,
    IOptions<DummyOptions>? dummy = null) : IPassingReplaySource
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private readonly DummyProfile profile = DummyProfile.For(dummy?.Value.Profile);

    public bool ReadsInTimeOrder => true;

    public PassingReplayCapability? Describe() => new(PassingReplayModes.Source,
        time.GetUtcNow().UtcDateTime - options.Value.Retention, options.Value.MaxRange, SupportsLoopFilter: true);

    public async IAsyncEnumerable<PassingReplayItem> ReadAsync(PassingReplayRange range, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var to = range.ToUtc < now ? range.ToUtc : now;
        foreach (var passing in DummySchedule.Between(range.FromUtc, to, profile))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (range.LoopIds is { Count: > 0 } loops && !loops.Contains(passing.LoopId)) continue;
            yield return passing;
        }
        await Task.CompletedTask;
    }

    // The limits only move with the clock, which every report reads anyway.
    public event EventHandler? CapabilityChanged { add { } remove { } }
}

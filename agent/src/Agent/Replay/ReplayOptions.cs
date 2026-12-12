using System.ComponentModel.DataAnnotations;

namespace VeloTime.Agent.Replay;

/// <summary>Passing replay settings, bound from the <c>Agent:Replay</c> configuration section.</summary>
public sealed class ReplayOptions
{
    public const string Section = "Agent:Replay";

    /// <summary>
    /// Advertise and run <c>AgentStore</c> replays. On by default; turn off for an agent that does not send passings
    /// through <c>MessagingService</c>, since its store is empty.
    /// </summary>
    [Display(Name = "Agent store replays", Description = "Advertise and run replays from the agent's own store. Turn off for an agent that does not send passings through the library.")]
    public bool AgentStoreEnabled { get; set; } = true;

    /// <summary>Longest range one <c>AgentStore</c> request may cover.</summary>
    [Display(Name = "Agent store max range", Description = "Longest range one agent store replay may cover.")]
    [Range(typeof(TimeSpan), "00:01:00", "365.00:00:00")]
    public TimeSpan AgentStoreMaxRange { get; set; } = TimeSpan.FromDays(30);

    /// <summary>Passings enqueued per transaction.</summary>
    [Display(Name = "Chunk size", Description = "Passings queued per transaction.")]
    [Range(1, 10_000)]
    public int ChunkSize { get; set; } = 200;

    /// <summary>
    /// The next chunk waits until at most this many outbox messages are pending, so a replay never holds more than
    /// about one chunk ahead of live passings in the sequenced outbox. Defaults to <see cref="ChunkSize"/>.
    /// </summary>
    [Display(Name = "Max pending outbox", Description = "The next chunk waits until at most this many messages are pending. Unset uses the chunk size.")]
    [Range(1, 1_000_000)]
    public int? MaxPendingOutbox { get; set; }

    /// <summary>
    /// Most replayed passings sent per second, averaged over chunks, so a long replay cannot fill the Service Bus topic
    /// faster than the platform's replay lane drains it (production cluster plan, Part 3). At the default 200 the 15
    /// million legacy passings take about 21 hours. Null or zero turns the limit off.
    /// </summary>
    [Display(Name = "Max passings per second", Description = "Most replayed passings sent per second. 0 turns the limit off.")]
    [Range(0, 100_000)]
    public int? MaxPassingsPerSecond { get; set; } = 200;

    /// <summary>Pause between chunks, and between backlog checks while waiting.</summary>
    [Display(Name = "Chunk pause", Description = "Pause between chunks and between backlog checks.")]
    [Range(typeof(TimeSpan), "00:00:00", "00:10:00")]
    public TimeSpan ChunkPause { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Longest a <c>Source</c> replay may run, counted from each start (a replay resumed after a restart gets the full
    /// time again). After it the replay cancels <see cref="IPassingReplaySource.ReadAsync"/>, publishes what was read and
    /// fails with reason <c>Timeout</c>, so a source that never ends cannot keep the agent <c>Busy</c>. Time a replay spends held while the agent is paused counts too. Null or zero turns
    /// the limit off. Raise it for a database-backed source with years of history.
    /// </summary>
    [Display(Name = "Source max duration", Description = "Longest a source replay may run. 0 turns the limit off.")]
    public TimeSpan? SourceMaxDuration { get; set; } = TimeSpan.FromHours(6);

    /// <summary>Minimum time between <c>Running</c> progress reports.</summary>
    [Display(Name = "Progress interval", Description = "Minimum time between progress reports.")]
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan ProgressInterval { get; set; } = TimeSpan.FromSeconds(5);
}

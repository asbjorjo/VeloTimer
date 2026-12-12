namespace VeloTime.Agent.Replay;

/// <summary>Passing replay settings, bound from the <c>Agent:Replay</c> configuration section.</summary>
public sealed class ReplayOptions
{
    public const string Section = "Agent:Replay";

    /// <summary>
    /// Advertise and run <c>AgentStore</c> replays. On by default; turn off for an agent that does not send passings
    /// through <c>MessagingService</c>, since its store is empty.
    /// </summary>
    public bool AgentStoreEnabled { get; set; } = true;

    /// <summary>Longest range one <c>AgentStore</c> request may cover.</summary>
    public TimeSpan AgentStoreMaxRange { get; set; } = TimeSpan.FromDays(30);

    /// <summary>Passings enqueued per transaction.</summary>
    public int ChunkSize { get; set; } = 200;

    /// <summary>
    /// The next chunk waits until at most this many outbox messages are pending, so a replay never holds more than
    /// about one chunk ahead of live passings in the sequenced outbox. Defaults to <see cref="ChunkSize"/>.
    /// </summary>
    public int? MaxPendingOutbox { get; set; }

    /// <summary>
    /// Most replayed passings sent per second, averaged over chunks, so a long replay cannot fill the Service Bus topic
    /// faster than the platform's replay lane drains it (production cluster plan, Part 3). At the default 200 the 15
    /// million legacy passings take about 21 hours. Null or zero turns the limit off.
    /// </summary>
    public int? MaxPassingsPerSecond { get; set; } = 200;

    /// <summary>Pause between chunks, and between backlog checks while waiting.</summary>
    public TimeSpan ChunkPause { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Longest a <c>Source</c> replay may run, counted from each start (a replay resumed after a restart gets the full
    /// time again). After it the replay cancels <see cref="IPassingReplaySource.ReadAsync"/>, publishes what was read and
    /// fails with reason <c>Timeout</c>, so a source that never ends cannot keep the agent <c>Busy</c>. Time a replay spends held while the agent is paused counts too. Null or zero turns
    /// the limit off. Raise it for a database-backed source with years of history.
    /// </summary>
    public TimeSpan? SourceMaxDuration { get; set; } = TimeSpan.FromHours(6);

    /// <summary>Minimum time between <c>Running</c> progress reports.</summary>
    public TimeSpan ProgressInterval { get; set; } = TimeSpan.FromSeconds(5);
}

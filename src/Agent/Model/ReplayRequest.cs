namespace VeloTime.Agent.Model;

/// <summary>
/// A <c>ReplayPassingsCommandV1</c> this agent has handled, kept so a redelivered command reports its earlier result
/// instead of running again, and so a replay interrupted by a restart is resumed.
/// </summary>
public class ReplayRequest
{
    public required Guid RequestId { get; init; }
    public required string Mode { get; init; }
    public DateTime FromUtc { get; init; }
    public DateTime ToUtc { get; init; }
    /// <summary>Loop filter; empty for all loops.</summary>
    public List<string> LoopIds { get; init; } = [];
    public DateTime ReceivedAtUtc { get; init; }
    /// <summary>One of <c>PassingReplayStates</c>.</summary>
    public required string State { get; set; }
    public int Read { get; set; }
    public int Published { get; set; }
    /// <summary>Passings a <c>Source</c> replay added to <c>agent.passing</c>; always 0 for <c>AgentStore</c>.</summary>
    public int NewInAgentStore { get; set; }
    /// <summary>Records a <c>Source</c> replay read but could not map to passings; always 0 for <c>AgentStore</c>.</summary>
    public int Rejected { get; set; }
    /// <summary>
    /// Resume point, saved with each chunk: every passing up to this time (and, for <c>AgentStore</c>, up to
    /// <see cref="CheckpointId"/> at that time) is published and counted. Null until the first chunk, and always null
    /// for a <c>Source</c> replay whose source does not read in time order.
    /// </summary>
    public DateTime? CheckpointTime { get; set; }
    /// <summary>The last published passing at <see cref="CheckpointTime"/>; <c>AgentStore</c> only.</summary>
    public Guid? CheckpointId { get; set; }
    public string? Reason { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public bool IsFinished => State is Interface.PassingReplayStates.Completed or Interface.PassingReplayStates.Failed
        or Interface.PassingReplayStates.Rejected;
}

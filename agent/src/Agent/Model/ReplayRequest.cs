using VeloTime.Agent.Interface.Messages.Events;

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
    /// <summary><see cref="Rejected"/> by reason; see <see cref="AddRejects"/> for the bounds.</summary>
    public Dictionary<string, int> RejectReasons { get; set; } = new(StringComparer.Ordinal);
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

    /// <summary>
    /// Adds rejects to <see cref="RejectReasons"/>. Reasons are trimmed and cut to
    /// <see cref="PassingReplayRejectReasonV1.MaxReasonLength"/>; once there are
    /// <see cref="PassingReplayRejectReasonV1.MaxReasons"/> reasons, new ones count under
    /// <see cref="PassingReplayRejectReasonV1.OtherReason"/>, so a source that puts record details in its reasons cannot
    /// grow the request without bound.
    /// </summary>
    public void AddRejects(IEnumerable<KeyValuePair<string, int>> rejects)
    {
        foreach (var (raw, count) in rejects)
        {
            if (count <= 0) continue;
            var reason = Normalize(raw);
            if (!RejectReasons.ContainsKey(reason)
                && RejectReasons.Keys.Count(k => k != PassingReplayRejectReasonV1.OtherReason) >= PassingReplayRejectReasonV1.MaxReasons - 1)
                reason = PassingReplayRejectReasonV1.OtherReason;
            RejectReasons[reason] = RejectReasons.GetValueOrDefault(reason) + count;
        }
    }

    /// <summary>The reasons for <c>PassingReplayStatusV1</c>, most frequent first.</summary>
    public List<PassingReplayRejectReasonV1> RejectReasonList() => RejectReasons
        .OrderByDescending(r => r.Value).ThenBy(r => r.Key, StringComparer.Ordinal)
        .Take(PassingReplayRejectReasonV1.MaxReasons)
        .Select(r => new PassingReplayRejectReasonV1(r.Key, r.Value)).ToList();

    private static string Normalize(string? reason)
    {
        var text = string.IsNullOrWhiteSpace(reason) ? "unknown" : reason.Trim();
        return text.Length <= PassingReplayRejectReasonV1.MaxReasonLength ? text : text[..PassingReplayRejectReasonV1.MaxReasonLength];
    }

    public bool IsFinished => State is Interface.PassingReplayStates.Completed or Interface.PassingReplayStates.Failed
        or Interface.PassingReplayStates.Rejected;
}

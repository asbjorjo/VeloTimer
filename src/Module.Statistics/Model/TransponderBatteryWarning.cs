namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A riding session where most passings were read poorly (docs/transponder-battery-warning.md), and the notice that
/// tells the transponder's owner. Written by the recompute worker in the session's transaction; the delivery worker
/// sends it to Notifications. <see cref="Id"/> is also the notice id, so a retried send never makes a second notice.
/// One row per session (<see cref="SessionId"/>); the newest row per transponder drives the cooldown.
/// </summary>
public class TransponderBatteryWarning
{
    public Guid Id { get; init; }
    public Guid SessionId { get; init; }
    public Guid TransponderId { get; init; }
    /// <summary>The session's owner (the transponder's owner at the session start), who receives the notice.</summary>
    public Guid UserId { get; init; }
    public Guid FacilityId { get; init; }
    public DateTime SessionStartUtc { get; init; }
    public DateTime SessionEndUtc { get; init; }
    /// <summary>Passings in the session (same-instant duplicates on one timing point count once, as in the session).</summary>
    public int Passings { get; init; }
    /// <summary>Passings the decoder flagged with low strength, low hits or low battery.</summary>
    public int PoorPassings { get; init; }
    public int LowStrengthPassings { get; init; }
    public int LowHitsPassings { get; init; }
    public int LowBatteryPassings { get; init; }
    public DateTime DetectedAtUtc { get; init; }
    /// <summary>When Notifications accepted the notice; null while pending.</summary>
    public DateTime? DeliveredAtUtc { get; set; }
    /// <summary>When the delivery worker stopped trying (the warning was too old to matter); null otherwise.</summary>
    public DateTime? AbandonedAtUtc { get; set; }
    public int Attempts { get; set; }
    public DateTime? NotBeforeUtc { get; set; }
    public string? LastError { get; set; }
}

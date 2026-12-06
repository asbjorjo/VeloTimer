namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A dirty range to recompute (plan §3.3). A null <see cref="TransponderId"/> means every transponder
/// with facts in the range (only those recorded at <see cref="InstallationId"/>, or at an installation assigned to
/// <see cref="FacilityId"/>, when set); the worker splits it into one request per transponder. Null bounds are
/// unbounded. The worker coalesces requests per transponder, expands them to whole sessions and deletes
/// them in the same transaction as the recomputed rows.
/// </summary>
public class RecomputeRequest
{
    public long Id { get; init; }
    public Guid? TransponderId { get; init; }
    /// <summary>Narrows a range-wide request to transponders with facts recorded at this installation.</summary>
    public Guid? InstallationId { get; init; }
    /// <summary>
    /// Narrows a range-wide request to transponders with facts recorded at an installation while it was assigned
    /// to this facility. The worker resolves the installations when it splits the request.
    /// </summary>
    public Guid? FacilityId { get; init; }
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public RecomputeReason Reason { get; init; }
    /// <summary>
    /// Claim order derived from <see cref="Reason"/> by the database (stored generated column): live passings
    /// first, then configuration and admin work, then replays. Indexed with the ID so a claim never sorts the backlog.
    /// </summary>
    public short ClaimPriority { get; private set; }
    /// <summary>
    /// What caused the request. Recompute jobs rely on it for <see cref="RecomputeReason.Manual"/>; replayed passings
    /// share one request per transponder, so a <see cref="RecomputeReason.Replay"/> request keeps only its first cause.
    /// </summary>
    public Guid? CausationId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    /// <summary>Failed attempts so far; the worker backs off until <see cref="NotBeforeUtc"/>.</summary>
    public int Attempts { get; set; }
    public DateTime? NotBeforeUtc { get; set; }
    public string? LastError { get; set; }
}

public enum RecomputeReason
{
    Passing = 0,
    Definition = 1,
    Configuration = 2,
    Manual = 3,
    /// <summary>A passing that came through the replay lane; claimed after every other reason.</summary>
    Replay = 4
}

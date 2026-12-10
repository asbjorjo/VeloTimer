using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A tracked recompute (plan §7, Phase 5): an administrator's "recompute range" request, or a recompute the system
/// queues after a change (<see cref="Trigger"/>). Its requests carry the job ID as <c>CausationId</c>, and the worker's
/// per-transponder requests keep that causation, so the job's progress is the number of its transponders still
/// pending. Live and replayed passings are not tracked as jobs. The job row itself is never read by the recompute.
/// </summary>
public class RecomputeJob
{
    public Guid Id { get; init; }
    public RecomputeJobTrigger Trigger { get; init; }
    /// <summary>What changed (a statistics configuration, an event, a derny transponder or a result), if anything.</summary>
    public Guid? CausationId { get; init; }
    public Guid? TransponderId { get; init; }
    public Guid? InstallationId { get; init; }
    public Guid? FacilityId { get; init; }
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public string? Note { get; init; }
    public Guid? RequestedByUserId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    /// <summary>
    /// Transponders the job queued itself; known once its range request is split (immediately for one transponder).
    /// </summary>
    public int? TotalTransponders { get; set; }
    /// <summary>
    /// Transponders the job skipped because a pending request for them already covered its range
    /// (<see cref="Service.Recompute.StatisticsRecomputeScheduler"/>).
    /// </summary>
    public int CoveredTransponders { get; set; }
    /// <summary>Set by the worker when the last of the job's requests commits. Best effort: progress is read from the requests.</summary>
    public DateTime? CompletedAtUtc { get; set; }
}

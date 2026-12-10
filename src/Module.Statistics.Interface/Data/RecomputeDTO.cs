namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// An administrator's request to recompute Statistics over a range (plan Phase 5). Null bounds are unbounded,
/// so leaving both out recomputes all history. <see cref="TransponderId"/> narrows the job to one transponder;
/// <see cref="InstallationId"/> narrows it to transponders with passings recorded at that installation. Times are UTC.
/// </summary>
public sealed record CreateRecomputeJobRequest(
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc,
    Guid? TransponderId,
    Guid? InstallationId,
    string? Note);

public enum RecomputeJobStatus
{
    /// <summary>The job's range has not been split into transponder work yet.</summary>
    Queued = 0,
    /// <summary>Some of the job's transponders are still waiting or retrying.</summary>
    Running = 1,
    /// <summary>Every transponder in the job has been recomputed.</summary>
    Completed = 2,
    /// <summary>
    /// Every transponder in the job already had recompute work waiting that covers the job's range, so the job queued
    /// nothing of its own; that earlier work picks up the change when it runs.
    /// </summary>
    AlreadyQueued = 3
}

/// <summary>What started a recompute job: an administrator, or a change the system recomputes after.</summary>
public enum RecomputeJobTrigger
{
    /// <summary>An administrator started the job on the recompute page.</summary>
    Admin = 0,
    /// <summary>A statistics item or configuration was created or changed.</summary>
    StatisticsConfiguration = 1,
    /// <summary>A facility's course layout or course points changed.</summary>
    CourseConfiguration = 2,
    /// <summary>A facility's sport changed.</summary>
    FacilitySport = 3,
    /// <summary>An installation moved to another facility.</summary>
    InstallationFacility = 4,
    /// <summary>A transponder's ownership changed.</summary>
    TransponderOwnership = 5,
    /// <summary>A transponder was marked as a derny, or no longer is.</summary>
    DernyTransponder = 6,
    /// <summary>A derny's periods on track changed, so the riders around it are re-marked as derny-paced or not.</summary>
    DernyPeriods = 7,
    /// <summary>An administrator invalidated or restored a result.</summary>
    EntryDecision = 8,
    /// <summary>A database migration changed how results are derived.</summary>
    Migration = 9
}

/// <summary>
/// A recompute job and its progress. Remaining counts transponders still waiting, including ones that are
/// retrying after a failure (Failing). Total is null until the job's range has been split, and counts only the
/// transponders the job queued itself: Covered counts transponders skipped because work already waiting for them
/// covered the job's range. Trigger says what started the job; CausationId names what changed (a statistics
/// configuration, an event, a derny transponder or a result) where there is one. Times are UTC.
/// </summary>
public sealed record RecomputeJobDTO(
    Guid Id,
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc,
    Guid? TransponderId,
    Guid? InstallationId,
    Guid? FacilityId,
    RecomputeJobTrigger Trigger,
    Guid? CausationId,
    string? Note,
    Guid? RequestedByUserId,
    DateTimeOffset CreatedAtUtc,
    RecomputeJobStatus Status,
    int? TotalTransponders,
    int CoveredTransponders,
    int RemainingTransponders,
    int FailingTransponders,
    string? LastError,
    DateTimeOffset? CompletedAtUtc);

/// <summary>Pending recompute requests for one reason (Passing, Definition, Configuration, Manual or Replay).</summary>
public sealed record RecomputeBacklogReasonDTO(string Reason, int Requests);

/// <summary>
/// Operational state of the Statistics projection. TransponderRequests and RangeRequests are pending recompute
/// requests (a range request is split into transponder requests before it runs). FailingRequests are retrying
/// after an error, with the most recent error in LastError. UnresolvedPassings are passing facts without a
/// facility or course point at their time; ManualDecisionReviews are manual invalidations a recompute could not keep.
/// </summary>
public sealed record RecomputeBacklogDTO(
    int TransponderRequests,
    int RangeRequests,
    int FailingRequests,
    DateTimeOffset? OldestRequestCreatedAtUtc,
    string? LastError,
    IReadOnlyList<RecomputeBacklogReasonDTO> ByReason,
    int UnresolvedPassings,
    int ManualDecisionReviews,
    DateTimeOffset? OldestManualDecisionReviewAtUtc);

/// <summary>The backlog plus the most recent recompute jobs, newest first.</summary>
public sealed record RecomputeOverviewDTO(RecomputeBacklogDTO Backlog, IReadOnlyList<RecomputeJobDTO> Jobs);

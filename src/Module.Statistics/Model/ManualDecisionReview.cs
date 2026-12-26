using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A manual invalidation a recompute could not keep (plan §5.4): its entry disappeared or its measured
/// values changed. The decision is recorded here for an administrator instead of being dropped or moved
/// to another entry. Entry fields are a snapshot of the entry as it was invalidated. A review is open until
/// <see cref="ResolvedAtUtc"/> is set; resolved reviews are kept as the record of what was decided.
/// </summary>
public class ManualDecisionReview
{
    public Guid Id { get; init; }
    public Guid EntryId { get; init; }
    public ManualDecisionReviewOutcome Outcome { get; init; }
    public Guid TransponderId { get; init; }
    public int StatisticsItemKey { get; init; }
    public int StatisticsItemConfigKey { get; init; }
    public short FacilityKey { get; init; }
    public DateTime TimeStart { get; init; }
    public DateTime TimeEnd { get; init; }
    public TimeSpan Duration { get; init; }
    public double? DistanceMetres { get; init; }
    public Guid? ChangedByUserId { get; init; }
    public DateTimeOffset? ChangedAtUtc { get; init; }
    public string? Note { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public ManualDecisionReviewResolution? Resolution { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    /// <summary>The entry the invalidation was re-applied to; null for a dismissed review.</summary>
    public Guid? ResolvedEntryId { get; set; }
}

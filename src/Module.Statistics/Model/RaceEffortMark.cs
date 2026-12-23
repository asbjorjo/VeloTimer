namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A result a rider or their coach marked as raced, which the race pace prediction starts from (docs/race-pace-plan.md).
/// Kept by transponder and time rather than entry ID, so it survives a recompute that replaces the entry.
/// </summary>
public class RaceEffortMark
{
    /// <summary>The rider (<see cref="StatsProfile.UserId"/>, no foreign key, as <see cref="RiderTotalMass"/>).</summary>
    public Guid UserId { get; init; }
    public Guid StatisticsItemId { get; init; }
    public Guid TransponderId { get; init; }
    public DateTime TimeStart { get; init; }
    public DateTime TimeEnd { get; init; }
    /// <summary>Who marked it: the rider or a coach.</summary>
    public Guid MarkedByUserId { get; init; }
    public DateTime MarkedAtUtc { get; init; }
}

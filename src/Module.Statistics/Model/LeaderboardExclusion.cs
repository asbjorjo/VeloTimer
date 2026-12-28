using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A period at a facility whose times are left out of leaderboards and records, with the reason a facility admin gave: a
/// race with mass starts, a derny session the loops did not see, or something else (docs/leaderboard-exclusions-plan.md).
/// The recompute marks every entry that overlaps it (<see cref="StatisticsEntry.LeaderboardExclusion"/>); a change queues
/// the facility over the period.
/// </summary>
public class LeaderboardExclusion
{
    public Guid Id { get; init; }
    public Guid FacilityId { get; init; }
    public LeaderboardExclusionKind Kind { get; set; }
    public string Reason { get; set; } = "";
    /// <summary>Inclusive.</summary>
    public DateTime StartsAtUtc { get; set; }
    /// <summary>Exclusive.</summary>
    public DateTime EndsAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    public Guid? CreatedByUserId { get; init; }
    public DateTime UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

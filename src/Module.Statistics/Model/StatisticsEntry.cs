using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A derived result. Written only by the recompute worker, which identifies it deterministically
/// (Simple: configuration and its start and end passings; Multi: configuration and its first and last
/// contributors), so a recompute updates it in place instead of duplicating it.
/// </summary>
public class StatisticsEntry
{
    public Guid Id { get; init; }
    public DateTime TimeStart { get; set; }
    public DateTime TimeEnd { get; set; }
    public StatisticsItem StatisticsItem { get; init; } = default!;
    /// <summary><see cref="Model.StatisticsItem.Key"/> of the item.</summary>
    public int StatisticsItemKey { get; init; }
    public StatisticsItemConfig StatisticsItemConfig { get; init; } = default!;
    /// <summary><see cref="Model.StatisticsItemConfig.Key"/> of the configuration.</summary>
    public int StatisticsItemConfigKey { get; init; }
    /// <summary><see cref="StatisticsConfigVersion.Key"/> of the configuration version the entry was derived with (the
    /// one holding at <see cref="TimeEnd"/>). Not part of the identity, so a new version only updates the entries it
    /// changes. No foreign key.</summary>
    public int StatisticsConfigVersionKey { get; set; }
    public Guid TransponderId { get; init; }
    public StatsProfile? StatsProfile { get; set; }
    public Guid? StatsProfileUserId { get; set; }
    public TimeSpan Duration { get; set; }
    public double Speed { get; set; }
    /// <summary>Distance in metres captured for this entry, when known.</summary>
    public double? DistanceMetres { get; set; }
    public StatisticsFacility Facility { get; set; } = default!;
    /// <summary><see cref="StatisticsFacility.Key"/> of the facility.</summary>
    public short FacilityKey { get; set; }
    /// <summary>The <see cref="RidingSession"/> the entry was derived in. Not part of the identity.</summary>
    public Guid SessionId { get; set; }
    /// <summary>Checkpoint outcome, independent of InvalidReason. False is retained even when another
    /// failure has display precedence. True for unconfigured entries and Multi entries (which use
    /// contributor validity). Each recompute re-evaluates it from the session's passings.</summary>
    public bool RequiredCoursePointsSatisfied { get; set; } = true;
    public bool IsValid { get; set; } = true;
    /// <summary>
    /// The entry overlaps a period a derny was on track at its facility (<see cref="DernyPresence"/>). Derny-paced
    /// entries stay valid and count toward lap totals, but are left out of Hall of Fame times and can be hidden on
    /// info screens. Each recompute re-evaluates it.
    /// </summary>
    public bool DernyPaced { get; set; }
    /// <summary>
    /// The kind of excluded period the entry overlaps (<see cref="Model.LeaderboardExclusion"/>), or None. An excluded
    /// entry stays valid and counts toward lap totals and the rider's own bests, but never on leaderboards, in the Hall of
    /// Fame times or among the best results. Each recompute re-evaluates it.
    /// </summary>
    public LeaderboardExclusionKind LeaderboardExclusion { get; set; }
    public StatisticsEntryInvalidReason? InvalidReason { get; set; }
    public Guid? ManualInvalidationChangedByUserId { get; set; }
    public DateTimeOffset? ManualInvalidationChangedAtUtc { get; set; }
    public string? ManualInvalidationNote { get; set; }
}

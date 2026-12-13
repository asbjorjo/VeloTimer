namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// Running all-time totals of valid, profile-linked <see cref="StatisticsEntry"/> rows per item, profile and facility.
/// Maintained only by PostgreSQL statement triggers on <c>statistics_entry</c>
/// (<see cref="Storage.StatisticsEntryTotals"/>), so every writer (recompute, validity, ownership) keeps it exact
/// in the same transaction. Read-only for application code. All-time lap counts and distances read it instead of
/// passing over every lap; a key with <see cref="EntryCount"/> 0 has no rows left.
/// </summary>
public class StatisticsEntryTotal
{
    public int StatisticsItemKey { get; init; }
    public Guid StatsProfileUserId { get; init; }
    public short FacilityKey { get; init; }
    /// <summary>Valid entries for the key.</summary>
    public long EntryCount { get; init; }
    /// <summary>Entries without a distance snapshot.</summary>
    public long NullDistanceCount { get; init; }
    /// <summary>Entries with a positive finite distance snapshot.</summary>
    public long PositiveDistanceCount { get; init; }
    /// <summary>Sum of the positive finite snapshots, in metres (exact numeric, so deltas never drift).</summary>
    public decimal PositiveDistanceSum { get; init; }
    /// <summary>Entries with a zero, negative or nonfinite snapshot.</summary>
    public long BadDistanceCount { get; init; }
}

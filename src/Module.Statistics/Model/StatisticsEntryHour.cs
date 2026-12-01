namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// One UTC hour of valid, profile-linked <see cref="StatisticsEntry"/> rows per item, facility and profile: the
/// lap-total counters of <see cref="StatisticsEntryTotal"/>, bucketed by the entry's end hour. Maintained only by
/// PostgreSQL statement triggers on <c>statistics_entry</c> (<see cref="Storage.StatisticsEntryHours"/>), which add
/// each statement's deltas in the writer's transaction. Read-only for application code. Windowed lap totals (info
/// screens, Today) read whole hours here and only the partial hours at the window's edges from the entries.
/// Leaderboards need no rollup: they probe <c>ix_statistics_entry_rider_best</c> per rider and facility.
/// </summary>
public class StatisticsEntryHour
{
    public int StatisticsItemKey { get; init; }
    public short FacilityKey { get; init; }
    /// <summary>UTC start of the hour: entries with <c>HourStart &lt;= TimeEnd &lt; HourStart + 1 h</c>.</summary>
    public DateTime HourStart { get; init; }
    public Guid StatsProfileUserId { get; init; }
    /// <summary>Valid entries in the hour; positive (the triggers delete hours that reach zero).</summary>
    public long EntryCount { get; init; }
    public long NullDistanceCount { get; init; }
    public long PositiveDistanceCount { get; init; }
    /// <summary>Sum of the positive finite snapshots, in metres.</summary>
    public decimal PositiveDistanceSum { get; init; }
    public long BadDistanceCount { get; init; }
}

namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// One UTC hour of valid, profile-linked <see cref="StatisticsEntry"/> rows per item, facility and profile: the
/// best entry (shortest duration, then earliest end, then id) and the lap-total counters of
/// <see cref="StatisticsEntryTotal"/>. Maintained only by PostgreSQL statement triggers on <c>statistics_entry</c>
/// (<see cref="Storage.StatisticsEntryHours"/>), which recompute every touched hour from the entries in the writer's
/// transaction. Read-only for application code. Windowed public leaderboards and lap totals (info screens, Today)
/// read whole hours here and only the partial hours at the window's edges from the entries.
/// </summary>
public class StatisticsEntryHour
{
    public Guid StatisticsItemId { get; init; }
    public Guid FacilityId { get; init; }
    /// <summary>UTC start of the hour: entries with <c>HourStart &lt;= TimeEnd &lt; HourStart + 1 h</c>.</summary>
    public DateTime HourStart { get; init; }
    public Guid StatsProfileUserId { get; init; }
    /// <summary>Valid entries in the hour; always positive (empty hours are deleted).</summary>
    public long EntryCount { get; init; }
    public long NullDistanceCount { get; init; }
    public long PositiveDistanceCount { get; init; }
    /// <summary>Sum of the positive finite snapshots, in metres.</summary>
    public decimal PositiveDistanceSum { get; init; }
    public long BadDistanceCount { get; init; }
    public Guid BestEntryId { get; init; }
    public TimeSpan BestDuration { get; init; }
    public DateTime BestTimeEnd { get; init; }
}

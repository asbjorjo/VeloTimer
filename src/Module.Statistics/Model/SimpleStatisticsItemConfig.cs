using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Statistics.Model;

public abstract class StatisticsItemConfig
{
    public Guid Id { get; set; }
    /// <summary>Compact surrogate key that entries store instead of <see cref="Id"/>. Database-generated.</summary>
    public int Key { get; set; }
    public required StatisticsItem StatisticsItem { get; set; }
    public Guid StatisticsItemId { get; set; }
    public TimeSpan? MinDuration { get; set; }
    public TimeSpan? MaxDuration { get; set; }
}

public class SimpleStatisticsItemConfig : StatisticsItemConfig
{
    public Guid CoursePointStart { get; set; }
    public Guid CoursePointEnd { get; set; }

    /// <summary>The Facilities layout validated when the ordered requirements were saved;
    /// null when no points are required. This is an external ID, not a database relationship.</summary>
    public Guid? RequiredCourseLayoutId { get; set; }

    /// <summary>Immutable configured snapshot of intermediate point IDs in forward course order.
    /// Empty preserves legacy behavior. Replace with a copied array only at a validated structural
    /// save; never reorder from a subsequently changed Facilities layout or mutate in place.</summary>
    public Guid[] RequiredCoursePointIds { get; set; } = [];

    /// <summary>Whether an attempt must pass every required point in order (All) or at least one (Any).
    /// All when no points are required.</summary>
    public StatisticsRequiredPointsMatch RequiredCoursePointsMatch { get; set; }

    /// <summary>Course points whose passings inside a result show as intermediate times (the 100 m split of a 200 m),
    /// in display order. Display only: not versioned and never part of derivation, so a change needs no recompute and
    /// applies to every result, past ones included.</summary>
    public Guid[] IntermediateCoursePointIds { get; set; } = [];

    /// <summary>Show a sprint breakdown with each result (lead-in lap, entry segment, segments, first and final part and
    /// the drop-off between them; docs/sprint-breakdown-plan.md). Display only like
    /// <see cref="IntermediateCoursePointIds"/>: not versioned and never part of derivation.</summary>
    public bool SprintBreakdown { get; set; }
}

public class  MultiStatisticsItemConfig : StatisticsItemConfig
{
    public required SimpleStatisticsItemConfig ParentConfig { get; set; }
    public Guid ParentConfigId { get; set; }
    public required int Repetitions { get; set; }
    /// <summary>Keep only each set's best window (fastest valid one, else fastest) instead of every sliding window.
    /// A set is a stretch of riding between track exits inside a riding session. Long efforts (3000 m, 4000 m) use
    /// it: leaderboards only read the best, and each lap would otherwise write a window that overlaps the previous
    /// one almost entirely. Stored in the <c>session_best_only</c> column, its name before sets.</summary>
    public bool SetBestOnly { get; set; }
}
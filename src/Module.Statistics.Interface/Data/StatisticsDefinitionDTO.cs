namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// Selects the authoritative source of an item distance. Numeric values are stable on the wire.
/// </summary>
public enum StatisticsDistanceMode
{
    Fixed = 0,
    CourseLayout = 1
}

/// <summary>Statistics item definition. Distance is metres and is authoritative only in Fixed mode.
/// An omitted or null DistanceMode in a legacy response means Fixed. In CourseLayout mode Distance
/// is zero solely for wire compatibility and MUST NOT be used as an actual or fallback distance.
/// </summary>
public sealed record StatisticsItemDTO(
    Guid Id,
    string Name,
    string Description,
    float Distance,
    TimeSpan? MinDuration = null,
    TimeSpan? MaxDuration = null)
{
    /// <summary>Current responses set the mode; omitted/null in a legacy response means Fixed.</summary>
    public StatisticsDistanceMode? DistanceMode { get; init; }

    /// <summary>The Hall of Fame category slug the item's times rank in, or null when it has none.</summary>
    public string? HallOfFameCategory { get; init; }

    /// <summary>
    /// The sport (a Facilities <c>SportType</c> name such as <c>TrackCycling</c>) whose sessions the item derives entries
    /// in, or null for every sport.
    /// </summary>
    public string? Sport { get; init; }
}

/// <summary>Save a Statistics item. On create, omitted/null DistanceMode means Fixed. On update,
/// omitted/null preserves the existing mode so legacy clients cannot accidentally change it.
/// Specify a mode to change it. CourseLayout uses Distance=0 only as a non-authoritative sentinel.
/// </summary>
public sealed record SaveStatisticsItemRequest(
    string Name,
    string Description,
    float Distance,
    TimeSpan? MinDuration = null,
    TimeSpan? MaxDuration = null)
{
    /// <summary>POST omission/null means Fixed; PUT omission/null preserves the stored mode. An explicit value changes it.</summary>
    public StatisticsDistanceMode? DistanceMode { get; init; }

    /// <summary>
    /// Hall of Fame category slug (lowercase letters, digits and hyphens, at most 32), unique per sport. POST
    /// omission/null means none; PUT omission/null preserves the stored value and an empty string removes it. The lap
    /// categories <c>lap</c> and <c>laps</c> are reserved: they come from each facility's layout.
    /// </summary>
    public string? HallOfFameCategory { get; init; }

    /// <summary>
    /// Sport filter: a Facilities <c>SportType</c> name such as <c>LongTrackSkating</c>, so the item derives entries only in
    /// sessions of that sport. POST omission/null means every sport; PUT omission/null preserves the stored value and an
    /// empty string removes it. Not dated: a change recomputes all history. The Hall of Fame category is unique per sport.
    /// </summary>
    public string? Sport { get; init; }

    /// <summary>
    /// PUT only: UTC instant from which the item's distance, mode and bounds apply to results. Omitted means changed
    /// values apply from now. With an instant, the submitted values are set in every version from it, also where they
    /// equal the current ones, so earlier values are replaced. Results before it keep the values that held then;
    /// backdating recomputes results from that instant.
    /// </summary>
    public DateTime? EffectiveFromUtc { get; init; }

    /// <summary>PUT only: true sets the submitted distance, mode and bounds in every version, from the start of history.
    /// Cannot be combined with <see cref="EffectiveFromUtc"/>.</summary>
    public bool? ApplyToAllHistory { get; init; }
}

public enum StatisticsConfigurationType
{
    Simple,
    Multi
}

public sealed record StatisticsConfigurationDTO(
    Guid Id,
    Guid StatisticsItemId,
    StatisticsConfigurationType Type,
    Guid? CoursePointStart,
    Guid? CoursePointEnd,
    Guid? ParentConfigId,
    int? Repetitions,
    TimeSpan? MinDuration = null,
    TimeSpan? MaxDuration = null)
{
    /// <summary>
    /// Simple requirements, or null when none are configured. Multi always returns null and
    /// inherits its Simple parent. An absent property in an older response also means none known.
    /// </summary>
    public StatisticsRequiredCoursePoints? RequiredCoursePoints { get; init; }

    /// <summary>
    /// Multi only (null for Simple): true keeps only each set's best window instead of every sliding
    /// window of the parent's entries.
    /// </summary>
    public bool? SetBestOnly { get; init; }

    /// <summary>
    /// Simple only (null for Multi): course points whose passings inside a result show as intermediate times, such as
    /// the 100 m line of a 200 m. Empty when none are configured. Display only: never versioned or recomputed.
    /// </summary>
    public IReadOnlyList<Guid>? IntermediateCoursePointIds { get; init; }

    /// <summary>
    /// Simple only (null for Multi): true returns a sprint breakdown (lead-in lap, entry segment, segments, drop-off)
    /// with each result on the rider and coach session routes. Display only: never versioned or recomputed.
    /// </summary>
    public bool? SprintBreakdown { get; init; }
}


public sealed record SaveStatisticsConfigurationRequest(
    Guid StatisticsItemId,
    StatisticsConfigurationType Type,
    Guid? CoursePointStart,
    Guid? CoursePointEnd,
    Guid? ParentConfigId,
    int? Repetitions,
    TimeSpan? MinDuration = null,
    TimeSpan? MaxDuration = null)
{
    /// <summary>
    /// For Simple create, omitted or null means no requirements. For Simple update, omitted or
    /// null preserves existing requirements (including the layout); a non-null value replaces them.
    /// Validate the resulting requirements against the proposed endpoints even when preserved.
    /// To clear, supply an object with null/omitted CourseLayoutId and an empty CoursePointIds array.
    /// A null/omitted CoursePointIds inside the object is invalid, not a clear. Multi requests must
    /// omit this property or set it to null; Multi inherits its parent.
    /// </summary>
    public StatisticsRequiredCoursePoints? RequiredCoursePoints { get; init; }

    /// <summary>
    /// Multi only: true keeps only each set's best window (fastest valid, else fastest) instead of every
    /// sliding window. On create, omitted or null means false; on update it preserves the current value. Simple
    /// requests must omit it or set it to null.
    /// </summary>
    public bool? SetBestOnly { get; init; }

    /// <summary>
    /// Simple only: course points (unique, at the endpoints' facility) whose passings inside a result show as
    /// intermediate times. On create, omitted or null means none; on update it preserves the current points and an
    /// empty array clears them. Display only: a change applies to every result at once and recomputes nothing. Multi
    /// requests must omit it or set it to null.
    /// </summary>
    public IReadOnlyList<Guid>? IntermediateCoursePointIds { get; init; }

    /// <summary>
    /// Simple only: true shows a sprint breakdown with each result. On create, omitted or null means false; on update it
    /// preserves the current value. Display only: applies to every result at once and recomputes nothing. Multi
    /// requests must omit it or set it to null.
    /// </summary>
    public bool? SprintBreakdown { get; init; }

    /// <summary>POST only: UTC instant from which the new configuration counts results. Omitted means all recorded history.</summary>
    public DateTime? ValidFromUtc { get; init; }

    /// <summary>
    /// PUT only: UTC instant from which the submitted values apply to results. Every value of the configuration itself
    /// is set in every version from it, also where it equals the current one, so earlier values are replaced. Results
    /// before it keep the values that held then; backdating recomputes results from that instant. Omitted: changed
    /// course points (start, end, required checkpoints and their layout) apply to all history, so replayed or older
    /// passings get the same checkpoint rules, and every other changed value applies from now.
    /// </summary>
    public DateTime? EffectiveFromUtc { get; init; }

    /// <summary>PUT only: true sets every submitted value in every version, from the start of history.
    /// Cannot be combined with <see cref="EffectiveFromUtc"/>.</summary>
    public bool? ApplyToAllHistory { get; init; }
}

/// <summary>
/// One dated version of a configuration over [ValidFromUtc, ValidToUtc) (null bounds are unbounded): every value
/// its results were derived with, including the item's distance, mode and bounds at the time.
/// </summary>
public sealed record StatisticsConfigurationVersionDTO(
    Guid Id,
    Guid StatisticsItemConfigId,
    Guid StatisticsItemId,
    DateTime? ValidFromUtc,
    DateTime? ValidToUtc,
    float Distance,
    StatisticsDistanceMode DistanceMode,
    TimeSpan? ItemMinDuration,
    TimeSpan? ItemMaxDuration,
    TimeSpan? MinDuration,
    TimeSpan? MaxDuration,
    Guid? CoursePointStart,
    Guid? CoursePointEnd,
    StatisticsRequiredCoursePoints? RequiredCoursePoints,
    Guid? ParentConfigId,
    int? Repetitions)
{
    /// <summary>Multi only (null for Simple): whether the version keeps only each set's best window.</summary>
    public bool? SetBestOnly { get; init; }

    /// <summary>
    /// When the edit that wrote this version was saved (UTC). An edit replaces the version spanning its effective
    /// instant and every later one, so later versions carry the time of the latest edit that reached them.
    /// </summary>
    public DateTime? CreatedAtUtc { get; init; }
}
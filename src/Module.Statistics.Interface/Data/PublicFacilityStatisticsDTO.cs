namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// One valid entry of a public profile. Duration keeps storage precision, speed is metres per second,
/// distance is the recorded snapshot in metres (null when none was recorded), and TimeEnd is UTC.
/// SplitDurations are the contributing parent entries' durations in completion order for a Multi
/// configuration entry; they are empty for Simple configuration entries and for Multi entries whose
/// contributors no longer match the configured repetitions.
/// IsBirthday and IsBestOfDay are set only when the request names a time zone: IsBirthday when it is the rider's
/// birthday there today and the rider shows a birthday flag (issue #406); IsBestOfDay when the entry ended today there
/// and no valid public entry of the item at the facility today is faster (ties all count).
/// DernyPaced marks a time ridden while a derny was on track (docs/derny-paced-plan.md).
/// </summary>
public sealed record PublicLatestEntryDTO(
    Guid Id,
    string ProfileName,
    TimeSpan Duration,
    double SpeedMetresPerSecond,
    double? DistanceMetres,
    DateTimeOffset TimeEnd,
    IReadOnlyList<TimeSpan> SplitDurations,
    bool IsBirthday = false,
    bool IsBestOfDay = false,
    bool DernyPaced = false)
{
    /// <summary>Intermediate times inside the result, in passing order (see <see cref="StatisticsIntermediateTimeDTO"/>).
    /// Empty when the configuration has no intermediate course points or the result passed none of them.</summary>
    public IReadOnlyList<StatisticsIntermediateTimeDTO> Intermediates { get; init; } = [];

    /// <summary>The rider's fastest valid time of the item at the facility today (request time zone), when the request
    /// asks for <c>riderDayBest</c>; the derny filter applies, the threshold does not. Null when not asked for or when
    /// the entry did not end today.</summary>
    public TimeSpan? RiderDayBest { get; init; }

    /// <summary>A running lap count: the rider's valid laps (the facility's lap item) at the facility today (request time
    /// zone) up to and including this entry's end, when the request asks for <c>riderLapCount</c>. Null when not asked
    /// for, when the entry did not end today, or when the facility's lap cannot be resolved.</summary>
    public long? RiderLapCount { get; init; }
}

/// <summary>Newest entries first (TimeEnd, then entry ID, both descending).</summary>
public sealed record PublicLatestEntriesDTO(IReadOnlyList<PublicLatestEntryDTO> Entries);

/// <summary>
/// One public profile's best (shortest) entry in the window. Rank is a competition rank by duration
/// (1, 1, 3); speed is metres per second and TimeEnd is UTC. IsBirthday is set only when the request names a time zone
/// and it is the rider's birthday there today and the rider shows a birthday flag. DernyPaced as on <see cref="PublicLatestEntryDTO"/>.
/// </summary>
public sealed record PublicLeaderboardRowDTO(
    int Rank,
    Guid EntryId,
    string ProfileName,
    TimeSpan Duration,
    double SpeedMetresPerSecond,
    DateTimeOffset TimeEnd,
    bool IsBirthday = false,
    bool DernyPaced = false);

/// <summary>Ordered by duration, then TimeEnd, then entry ID; never expanded for ties at the limit.</summary>
public sealed record PublicLeaderboardDTO(IReadOnlyList<PublicLeaderboardRowDTO> Rows);

/// <summary>
/// One public profile's valid default-lap entries in the window and their summed distance in metres.
/// Rank is a competition rank by the selected measure. IsBirthday as on <see cref="PublicLeaderboardRowDTO"/>.
/// </summary>
public sealed record PublicLapTotalsRowDTO(int Rank, string ProfileName, long LapCount, double TotalDistanceMetres, bool IsBirthday = false);

/// <summary>
/// IsAvailable is false (with no rows and no item ID) when no default lap item is defined.
/// StatisticsItemId identifies the default lap item that was counted.
/// </summary>
public sealed record PublicLapTotalsDTO(bool IsAvailable, Guid? StatisticsItemId, IReadOnlyList<PublicLapTotalsRowDTO> Rows);

public enum PublicLapTotalsMeasure
{
    Laps,
    Distance
}

/// <summary>
/// Optional duration threshold in seconds: only results with a duration strictly below <see cref="Below"/> and/or
/// strictly above <see cref="Above"/>. Either or both may be set; when both are, Above is less than Below.
/// </summary>
public sealed record PublicDurationThreshold(double? Below = null, double? Above = null)
{
    public static readonly PublicDurationThreshold None = new();

    public bool IsEmpty => Below is null && Above is null;
}

/// <summary>
/// Validated latest-entries selection; Threshold keeps only entries inside it; ExcludeDernyPaced leaves out entries
/// that overlap a derny on track. TimeZone (IANA) turns on the birthday and best-of-day flags for today there.
/// RiderDayBest and RiderLapCount (both need TimeZone) add each shown rider's best time and lap count today.
/// </summary>
public sealed record PublicLatestRequest(Guid FacilityId, Guid StatisticsItemId, int Limit,
    PublicDurationThreshold? Threshold = null, bool ExcludeDernyPaced = false, string? TimeZone = null,
    bool RiderDayBest = false, bool RiderLapCount = false);

/// <summary>
/// Validated leaderboard selection; the window is [From, To) in UTC, each bound optional. Threshold keeps only riders
/// whose best in the window is inside it; ranks count the riders shown. ExcludeDernyPaced ranks each rider's best
/// unpaced time (derny-paced entries are left out before the best is taken). TimeZone (IANA) turns on the birthday
/// flags for today there.
/// </summary>
public sealed record PublicLeaderboardRequest(Guid FacilityId, Guid StatisticsItemId, DateTimeOffset? From, DateTimeOffset? To, int Limit,
    PublicDurationThreshold? Threshold = null, bool ExcludeDernyPaced = false, string? TimeZone = null);

/// <summary>
/// Validated lap-totals selection; the window is [From, To) in UTC, each bound optional. A null facility
/// counts every facility.
/// </summary>
/// <param name="Sport">All-facility totals only: count only facilities currently in this sport (a Facilities
/// <c>SportType</c> name, docs/multi-sport-plan.md); null counts every visible facility.</param>
/// <param name="TimeZone">One facility only: an IANA zone that turns on the birthday flags for today there.</param>
public sealed record PublicLapTotalsRequest(Guid? FacilityId, DateTimeOffset? From, DateTimeOffset? To, int Limit, PublicLapTotalsMeasure Measure,
    string? Sport = null, string? TimeZone = null);

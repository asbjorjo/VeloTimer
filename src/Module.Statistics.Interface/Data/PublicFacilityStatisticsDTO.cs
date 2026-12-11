namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// One valid entry of a public profile. Duration keeps storage precision, speed is metres per second,
/// distance is the recorded snapshot in metres (null when none was recorded), and TimeEnd is UTC.
/// SplitDurations are the contributing parent entries' durations in completion order for a Multi
/// configuration entry; they are empty for Simple configuration entries and for Multi entries whose
/// contributors no longer match the configured repetitions.
/// </summary>
public sealed record PublicLatestEntryDTO(
    Guid Id,
    string ProfileName,
    TimeSpan Duration,
    double SpeedMetresPerSecond,
    double? DistanceMetres,
    DateTimeOffset TimeEnd,
    IReadOnlyList<TimeSpan> SplitDurations)
{
    /// <summary>Intermediate times inside the result, in passing order (see <see cref="StatisticsIntermediateTimeDTO"/>).
    /// Empty when the configuration has no intermediate course points or the result passed none of them.</summary>
    public IReadOnlyList<StatisticsIntermediateTimeDTO> Intermediates { get; init; } = [];
}

/// <summary>Newest entries first (TimeEnd, then entry ID, both descending).</summary>
public sealed record PublicLatestEntriesDTO(IReadOnlyList<PublicLatestEntryDTO> Entries);

/// <summary>
/// One public profile's best (shortest) entry in the window. Rank is a competition rank by duration
/// (1, 1, 3); speed is metres per second and TimeEnd is UTC.
/// </summary>
public sealed record PublicLeaderboardRowDTO(
    int Rank,
    Guid EntryId,
    string ProfileName,
    TimeSpan Duration,
    double SpeedMetresPerSecond,
    DateTimeOffset TimeEnd);

/// <summary>Ordered by duration, then TimeEnd, then entry ID; never expanded for ties at the limit.</summary>
public sealed record PublicLeaderboardDTO(IReadOnlyList<PublicLeaderboardRowDTO> Rows);

/// <summary>
/// One public profile's valid default-lap entries in the window and their summed distance in metres.
/// Rank is a competition rank by the selected measure.
/// </summary>
public sealed record PublicLapTotalsRowDTO(int Rank, string ProfileName, long LapCount, double TotalDistanceMetres);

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
/// that overlap a derny on track.
/// </summary>
public sealed record PublicLatestRequest(Guid FacilityId, Guid StatisticsItemId, int Limit,
    PublicDurationThreshold? Threshold = null, bool ExcludeDernyPaced = false);

/// <summary>
/// Validated leaderboard selection; the window is [From, To) in UTC, each bound optional. Threshold keeps only riders
/// whose best in the window is inside it; ranks count the riders shown. ExcludeDernyPaced ranks each rider's best
/// unpaced time (derny-paced entries are left out before the best is taken).
/// </summary>
public sealed record PublicLeaderboardRequest(Guid FacilityId, Guid StatisticsItemId, DateTimeOffset? From, DateTimeOffset? To, int Limit,
    PublicDurationThreshold? Threshold = null, bool ExcludeDernyPaced = false);

/// <summary>
/// Validated lap-totals selection; the window is [From, To) in UTC, each bound optional. A null facility
/// counts every facility.
/// </summary>
/// <param name="Sport">All-facility totals only: count only facilities currently in this sport (a Facilities
/// <c>SportType</c> name, docs/multi-sport-plan.md); null counts every visible facility.</param>
public sealed record PublicLapTotalsRequest(Guid? FacilityId, DateTimeOffset? From, DateTimeOffset? To, int Limit, PublicLapTotalsMeasure Measure,
    string? Sport = null);

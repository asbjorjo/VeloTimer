namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>A page of the signed-in rider's riding sessions, newest first.</summary>
/// <param name="Sessions">The sessions on this page.</param>
/// <param name="NextOffset">The next page offset, or null when complete.</param>
public sealed record RiderSessionsPageDTO(IReadOnlyList<RiderSessionSummaryDTO> Sessions, int? NextOffset);

/// <summary>
/// One riding session of the signed-in rider. Times have UTC offsets; distance is metres; speeds are metres per
/// second. Time on track runs from the first to the last passing; moving time leaves out pauses of two minutes or more.
/// </summary>
/// <param name="Id">The session identifier.</param>
/// <param name="FacilityId">The facility ridden at.</param>
/// <param name="TimeStart">The first passing.</param>
/// <param name="TimeEnd">The last passing.</param>
/// <param name="TimeOnTrack">From the first to the last passing.</param>
/// <param name="MovingTime">Time riding, without pauses of two minutes or more.</param>
/// <param name="DistanceMetres">Distance covered.</param>
/// <param name="AverageSpeed">Distance over moving time, or null when there is no moving time.</param>
/// <param name="MaxSpeed">Fastest sample, or null when the session has no samples.</param>
/// <param name="ValidEntryCount">Valid results in the session.</param>
/// <param name="Items">The statistics items with at least one result in the session, by name.</param>
/// <param name="Sport">The facility's sport when the session started (a Facilities <c>SportType</c> name, docs/multi-sport-plan.md).</param>
/// <param name="ClosesAt">When the session closes if no passing follows (the last passing plus the sport's session gap);
/// until then it may still grow. Null from older services.</param>
public sealed record RiderSessionSummaryDTO(
    Guid Id,
    Guid FacilityId,
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    TimeSpan TimeOnTrack,
    TimeSpan MovingTime,
    double DistanceMetres,
    double? AverageSpeed,
    double? MaxSpeed,
    int ValidEntryCount,
    IReadOnlyList<RiderSessionItemDTO> Items,
    string Sport = "TrackCycling",
    DateTimeOffset? ClosesAt = null);

/// <summary>A statistics item ridden in a session. IsLap: the facility's lap item (distance from the course layout).</summary>
public sealed record RiderSessionItemDTO(Guid StatisticsItemId, string Name, bool IsLap = false);

/// <summary>A session with the rider's best valid result for each statistics item ridden in it.</summary>
public sealed record RiderSessionDetailDTO(RiderSessionSummaryDTO Session, IReadOnlyList<RiderSessionItemBestDTO> Bests)
{
    /// <summary>Periods at the facility that overlap the session and do not count on leaderboards, earliest first.</summary>
    public IReadOnlyList<SessionLeaderboardExclusionDTO> LeaderboardExclusions { get; init; } = [];
}

/// <summary>
/// The best valid result of one statistics item in a session (shortest duration, then earliest end). Best fields
/// are null when every attempt was invalid. Speed is metres per second.
/// </summary>
/// <param name="IsPersonalBest">The session best is the rider's all-time best valid result for the item.</param>
/// <param name="PreviousSessionId">The rider's latest earlier session with a valid result for the item.</param>
/// <param name="PreviousSessionStart">Start of that session.</param>
/// <param name="PreviousBestDuration">The rider's best valid result for the item in that session.</param>
/// <param name="BestDernyPaced">The session best was ridden while a derny was on track.</param>
/// <param name="IsLap">The facility's lap item (distance from the course layout), whatever its name.</param>
/// <param name="BestLeaderboardExclusion">Why the session best does not count on leaderboards, or null when it does.</param>
public sealed record RiderSessionItemBestDTO(
    Guid StatisticsItemId,
    string Name,
    double ItemDistanceMetres,
    Guid? BestEntryId,
    TimeSpan? BestDuration,
    double? BestSpeed,
    DateTimeOffset? BestTimeEnd,
    int ValidCount,
    int TotalCount,
    bool IsPersonalBest,
    Guid? PreviousSessionId,
    DateTimeOffset? PreviousSessionStart,
    TimeSpan? PreviousBestDuration,
    bool BestDernyPaced = false,
    bool IsLap = false,
    LeaderboardExclusionKind? BestLeaderboardExclusion = null);

/// <summary>
/// One result of the rider in a session. Speed is metres per second; distance is metres when known. DernyPaced: ridden
/// while a derny was on track at the facility. LeaderboardExclusion: why the result does not count on leaderboards, or
/// null when it does.
/// </summary>
public sealed record RiderSessionEntryDTO(
    Guid Id,
    Guid StatisticsItemId,
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    TimeSpan Duration,
    double Speed,
    double? DistanceMetres,
    bool IsValid,
    StatisticsEntryInvalidReason? InvalidReason,
    bool DernyPaced = false,
    LeaderboardExclusionKind? LeaderboardExclusion = null)
{
    /// <summary>Intermediate times inside the result, in passing order (see <see cref="StatisticsIntermediateTimeDTO"/>).
    /// Empty when the configuration has no intermediate course points or the result passed none of them.</summary>
    public IReadOnlyList<StatisticsIntermediateTimeDTO> Intermediates { get; init; } = [];

    /// <summary>Sprint breakdown of the result (see <see cref="StatisticsSprintBreakdownDTO"/>); null unless its
    /// configuration has the sprint breakdown switched on.</summary>
    public StatisticsSprintBreakdownDTO? Breakdown { get; init; }

    /// <summary>For a result of a Multi configuration (laps of a parent item, such as a 4000 m of 16 laps), the number of
    /// parts it is made of; its parts come from <c>entries/{id}/parts</c>. Null for other results.</summary>
    public int? PartCount { get; init; }
}

/// <summary>The session's samples in time order; Truncated means the session had more than the limit.</summary>
public sealed record RiderSessionSamplesDTO(IReadOnlyList<RiderSessionSampleDTO> Samples, bool Truncated);

/// <summary>
/// A session's sets and flying efforts, worked out from all its samples so the session page does not need them up front
/// (docs/rider-sessions-plan.md, phase 5). Truncated means the session had more samples than the server reads.
/// </summary>
public sealed record RiderSessionSetsDTO(IReadOnlyList<RiderSessionSetDTO> Sets, IReadOnlyList<RiderFlyingEffortDTO> Flying, bool Truncated);

/// <summary>
/// One stretch of riding between track exits (no passing for 2 minutes or more). Distance is metres; speeds are metres
/// per second. MaxSpeed and Speed leave out samples of invalid efforts, so a double read does not show as a top speed.
/// </summary>
/// <param name="BreakBefore">Time off the track before the set; null for the first set.</param>
/// <param name="SampleCount">Samples in the set, for the set's sample read (samples?from=Start&amp;to=End).</param>
/// <param name="Speed">The set's speed line: one point per moving sample, or, in long sessions, the average speed of
/// consecutive samples so the whole session stays within a few hundred points.</param>
public sealed record RiderSessionSetDTO(int Number, DateTimeOffset Start, DateTimeOffset End, double DistanceMetres, double? MaxSpeed,
    TimeSpan? BreakBefore, int SampleCount, IReadOnlyList<RiderSessionSpeedPointDTO> Speed);

/// <summary>Speed in metres per second at a time.</summary>
public sealed record RiderSessionSpeedPointDTO(DateTimeOffset Time, double Speed);

/// <summary>The fastest stretch of at least <paramref name="TargetMetres"/> without a pause, as an estimate over exactly that distance.</summary>
public sealed record RiderFlyingEffortDTO(double TargetMetres, TimeSpan Time, double SpeedMetresPerSecond);

/// <summary>Two consecutive passings. Distance is metres; speed is metres per second.</summary>
/// <param name="ClosedLoopDistanceMetres">The full lap length of the track layout ridden, when Facilities knows it
/// (used to split exported activities into laps).</param>
/// <param name="CourseLayoutId">The layout ridden, when known (places exported activities on the layout's map outline).</param>
/// <param name="CoursePointStartId">The course point of the passing that starts the sample.</param>
/// <param name="CoursePointEndId">The course point of the passing that ends the sample.</param>
public sealed record RiderSessionSampleDTO(
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    TimeSpan Duration,
    double DistanceMetres,
    double Speed,
    double? ClosedLoopDistanceMetres = null,
    Guid? CourseLayoutId = null,
    Guid? CoursePointStartId = null,
    Guid? CoursePointEndId = null);

/// <summary>The statistics items a rider shows on their session pages, in their order (at most 50).</summary>
/// <param name="StatisticsItemIds">Item identifiers; an empty list means "every item ridden".</param>
public sealed record RiderSessionItemsDTO(IReadOnlyList<Guid> StatisticsItemIds);

/// <summary>The rider's best valid result for one statistics item in each of their latest sessions, oldest first.</summary>
public sealed record RiderItemTrendDTO(Guid StatisticsItemId, IReadOnlyList<RiderSessionBestPointDTO> Sessions);

/// <summary>Sprint drop-off per session for an item, oldest session first (docs/sprint-breakdown-plan.md).</summary>
public sealed record RiderDropOffTrendDTO(Guid StatisticsItemId, IReadOnlyList<RiderSessionDropOffPointDTO> Sessions);

/// <summary>
/// One session's sprint drop-off for an item. Drop-offs are fractions (positive is slower at the end); speeds are metres
/// per second.
/// </summary>
/// <param name="Efforts">Of the session's fastest valid efforts that were broken down (each session gets an equal share of
/// 500), those with a drop-off.</param>
/// <param name="MedianDropOff">Median drop-off of those efforts; null when none has one.</param>
/// <param name="FastestDropOff">Drop-off of the session's fastest valid effort; null when it has none.</param>
/// <param name="FastestDuration">Time of the session's fastest valid effort.</param>
/// <param name="MedianEntrySpeed">Median entry speed (the passing pair ending at the start) of the fastest efforts broken down.</param>
public sealed record RiderSessionDropOffPointDTO(Guid SessionId, DateTimeOffset TimeStart, int Efforts, double? MedianDropOff,
    double? FastestDropOff, TimeSpan? FastestDuration, double? MedianEntrySpeed);

/// <summary>One session's best result for an item. Speed is metres per second.</summary>
public sealed record RiderSessionBestPointDTO(Guid SessionId, DateTimeOffset TimeStart, TimeSpan BestDuration, double BestSpeed);

/// <summary>A rider's statistics profile as the rider or their coach sees it (private or not), for the "Riders I coach" switcher.</summary>
/// <param name="UserId">The rider's user id.</param>
/// <param name="ProfileName">The rider's profile name.</param>
/// <param name="IsPublic">Whether the rider shows on public statistics.</param>
public sealed record RiderProfileDTO(Guid UserId, string ProfileName, bool IsPublic);

/// <summary>
/// The facilities where the signed-in rider rode in the last <paramref name="Days"/> days, most recent first (at most
/// five). The WebUI shows these facilities' notices to the rider (issue #213).
/// </summary>
public sealed record RiderRecentFacilitiesDTO(IReadOnlyList<Guid> FacilityIds, int Days);

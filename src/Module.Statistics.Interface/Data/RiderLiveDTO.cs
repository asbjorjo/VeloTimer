namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// Event types of the live rider streams (<c>GET /me/live</c>, <c>/riders/{riderId}/live</c> and the squad stream
/// <c>/coach/live</c>, docs/live-rider-feed-plan.md). Each event's data is
/// one JSON object: <see cref="Session"/> a <see cref="RiderLiveSessionStateDTO"/>, <see cref="Sample"/> a
/// <see cref="RiderLiveSampleDTO"/>, <see cref="Entry"/> a <see cref="RiderLiveEntryDTO"/>, <see cref="Revised"/> a
/// <see cref="RiderLiveRevisedDTO"/> and <see cref="Heartbeat"/> an empty object.
/// </summary>
public static class RiderLiveEvents
{
    /// <summary>The live session changed (or, with a null session, ended).</summary>
    public const string Session = "session";
    /// <summary>A sample (two consecutive passings: a split or a lap) was added or changed.</summary>
    public const string Sample = "sample";
    /// <summary>A result for a statistics item was added or changed.</summary>
    public const string Entry = "entry";
    /// <summary>Samples or results sent earlier were removed (a late passing or a replay rebuilt them).</summary>
    public const string Revised = "revised";
    /// <summary>Sent when nothing else was for a while, so the client knows the stream is alive.</summary>
    public const string Heartbeat = "heartbeat";
}

/// <summary>
/// The rider's live session, or none. Sent first on every stream (once per rider on a squad stream) and whenever the
/// session changes.
/// </summary>
/// <param name="RiderId">The rider the event is about; every event carries it so squad streams can tell riders apart.</param>
/// <param name="Session">The live session, or null when the rider is not riding or it is not shown.</param>
/// <param name="LiveTimingOffFacilityId">Set, with a null session, when the rider is riding at a facility whose admin
/// switched live timing off: the session is recorded but not streamed.</param>
public sealed record RiderLiveSessionStateDTO(Guid RiderId, RiderSessionSummaryDTO? Session, Guid? LiveTimingOffFacilityId = null);

/// <summary>
/// The rider's live riding session (its last passing less than the session gap ago) with its samples and the rider's
/// results, both ordered by end time. With <c>since</c>, only rows that ended after it are included.
/// </summary>
/// <param name="Session">The session summary.</param>
/// <param name="Samples">Samples in the session, oldest first.</param>
/// <param name="Entries">The rider's results in the session, oldest first.</param>
/// <param name="Latest">The latest end time included; pass it as <c>since</c> on the next read.</param>
public sealed record RiderLiveSessionDTO(
    RiderSessionSummaryDTO Session,
    IReadOnlyList<RiderLiveSampleDTO> Samples,
    IReadOnlyList<RiderLiveEntryDTO> Entries,
    DateTimeOffset? Latest);

/// <summary>
/// Two consecutive passings of the rider (a split between timing points, or a full lap when both are the same
/// point). Distance is metres; speed is metres per second.
/// </summary>
/// <param name="Id">Stable while the passings are unchanged; a revision may replace it.</param>
/// <param name="RiderId">The rider who rode it.</param>
/// <param name="ClosedLoopDistanceMetres">The full lap length of the track layout ridden, when known.</param>
public sealed record RiderLiveSampleDTO(
    Guid Id,
    Guid RiderId,
    Guid SessionId,
    Guid CoursePointStartId,
    Guid CoursePointEndId,
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    TimeSpan Duration,
    double DistanceMetres,
    double Speed,
    double? ClosedLoopDistanceMetres);

/// <summary>One result of the rider for a statistics item. Speed is metres per second; distances are metres.</summary>
/// <param name="Id">Stable while the measurement is unchanged; a revision may replace it.</param>
/// <param name="RiderId">The rider the result belongs to.</param>
public sealed record RiderLiveEntryDTO(
    Guid Id,
    Guid RiderId,
    Guid SessionId,
    Guid StatisticsItemId,
    string ItemName,
    double ItemDistanceMetres,
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    TimeSpan Duration,
    double Speed,
    double? DistanceMetres,
    bool IsValid,
    StatisticsEntryInvalidReason? InvalidReason);

/// <summary>Ids of the rider's samples and results sent earlier on this stream that no longer exist.</summary>
public sealed record RiderLiveRevisedDTO(Guid RiderId, IReadOnlyList<Guid> RemovedSampleIds, IReadOnlyList<Guid> RemovedEntryIds);

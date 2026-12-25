namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// Event types of the public facility live stream (<c>GET /public/facilities/{facilityId}/live</c>,
/// docs/live-rider-feed-plan.md "Facility stream"). Each event's data is one JSON object: <see cref="Snapshot"/> a
/// <see cref="FacilityLiveSnapshotDTO"/>, <see cref="Rider"/> a <see cref="FacilityLiveRiderDTO"/>, <see cref="Left"/> a
/// <see cref="FacilityLiveRiderLeftDTO"/>, <see cref="Sample"/> a <see cref="FacilityLiveSampleDTO"/>, <see cref="Entry"/> a
/// <see cref="FacilityLiveEntryDTO"/>, <see cref="Revised"/> a <see cref="FacilityLiveRevisedDTO"/> and
/// <see cref="Heartbeat"/> an empty object.
/// </summary>
public static class FacilityLiveEvents
{
    /// <summary>Everything on track now. Always the first event: it replaces whatever the client held before.</summary>
    public const string Snapshot = "snapshot";
    /// <summary>A rider came on track, or their profile name or lap count changed.</summary>
    public const string Rider = "rider";
    /// <summary>A rider is no longer on track or no longer public; drop their rows.</summary>
    public const string Left = "left";
    /// <summary>A sample (two consecutive passings: a split or a lap) was added or changed.</summary>
    public const string Sample = "sample";
    /// <summary>A valid result for a statistics item was added or changed.</summary>
    public const string Entry = "entry";
    /// <summary>Samples or results sent earlier were removed (a late passing, a replay or a moderator).</summary>
    public const string Revised = "revised";
    /// <summary>Sent when nothing else was for a while, so the client knows the stream is alive.</summary>
    public const string Heartbeat = "heartbeat";
}

/// <summary>The public riders on track at a facility, with their samples and valid results of the last <paramref name="Window"/>.</summary>
/// <param name="AsOfUtc">When the state was read.</param>
/// <param name="Window">A rider is on track until this long after their last passing.</param>
/// <param name="Riders">By start time.</param>
/// <param name="Samples">Oldest first.</param>
/// <param name="Entries">Oldest first.</param>
public sealed record FacilityLiveSnapshotDTO(
    Guid FacilityId,
    DateTimeOffset AsOfUtc,
    TimeSpan Window,
    IReadOnlyList<FacilityLiveRiderDTO> Riders,
    IReadOnlyList<FacilityLiveSampleDTO> Samples,
    IReadOnlyList<FacilityLiveEntryDTO> Entries);

/// <summary>A public rider on track. The riding session identifies them on this stream; their account id is not sent.</summary>
/// <param name="TimeStart">The session's first passing.</param>
public sealed record FacilityLiveRiderDTO(Guid SessionId, string ProfileName, DateTimeOffset TimeStart)
{
    /// <summary>The rider's valid laps in this session, counted like lap totals (derny-paced laps count). Null when the
    /// facility's lap is not known.</summary>
    public int? LapCount { get; init; }
}

/// <summary>The rider with this session is no longer shown.</summary>
public sealed record FacilityLiveRiderLeftDTO(Guid SessionId);

/// <summary>
/// Two consecutive passings of a rider: at <paramref name="TimeEnd"/> they were at <paramref name="CoursePointEndId"/>.
/// Distance is metres; speed is metres per second.
/// </summary>
/// <param name="Id">Stable while the passings are unchanged; a revision may replace it.</param>
/// <param name="CourseLayoutId">The track layout ridden, when known.</param>
/// <param name="ClosedLoopDistanceMetres">The full lap length of the track layout ridden, when known.</param>
public sealed record FacilityLiveSampleDTO(
    Guid Id,
    Guid SessionId,
    Guid CoursePointStartId,
    Guid CoursePointEndId,
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    TimeSpan Duration,
    double DistanceMetres,
    double Speed,
    Guid? CourseLayoutId,
    double? ClosedLoopDistanceMetres);

/// <summary>One valid result of a rider for a statistics item. Speed is metres per second; distances are metres.</summary>
/// <param name="Id">Stable while the measurement is unchanged; a revision may replace it.</param>
/// <param name="DernyPaced">Ridden while a derny was on track.</param>
public sealed record FacilityLiveEntryDTO(
    Guid Id,
    Guid SessionId,
    Guid StatisticsItemId,
    string ItemName,
    double ItemDistanceMetres,
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    TimeSpan Duration,
    double Speed,
    double? DistanceMetres,
    bool DernyPaced);

/// <summary>Ids of samples and results sent earlier on this stream that no longer exist or count.</summary>
public sealed record FacilityLiveRevisedDTO(IReadOnlyList<Guid> RemovedSampleIds, IReadOnlyList<Guid> RemovedEntryIds);

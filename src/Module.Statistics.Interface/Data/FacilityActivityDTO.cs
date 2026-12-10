namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>Bucket sizes of the facility activity series.</summary>
public static class FacilityActivityBuckets
{
    public const string Hour = "hour";
    public const string Day = "day";
    public const string Week = "week";

    /// <summary>The most buckets one series may hold for each size.</summary>
    public static int MaximumCount(string bucket) => bucket switch
    {
        Hour => 168,
        Day => 92,
        Week => 60,
        _ => 0
    };
}

/// <summary>
/// One local bucket of a facility's riding activity. <see cref="Start"/> is the UTC instant the bucket starts in the
/// facility's time zone. Every session at the facility counts, private profiles and unowned transponders included, in
/// the bucket it starts in. Riders are distinct statistics profiles plus distinct unowned transponders.
/// </summary>
public sealed record FacilityActivityBucketDTO(
    DateTimeOffset Start,
    int Riders,
    int Sessions,
    double DistanceMetres,
    TimeSpan RideTime);

/// <summary>
/// A facility's activity for the admin overview (docs/facility-admin-overview-plan.md): the last
/// <c>count</c> buckets ending with the current one, and the same number of buckets before them. Distances are in
/// metres. <see cref="ActiveNow"/> counts riders whose session at the facility ended at most
/// <see cref="ActiveWindow"/> before <see cref="AsOfUtc"/>.
/// </summary>
public sealed record FacilityActivitySeriesDTO(
    Guid FacilityId,
    string Bucket,
    string TimeZone,
    IReadOnlyList<FacilityActivityBucketDTO> Buckets,
    IReadOnlyList<FacilityActivityBucketDTO> Previous,
    int ActiveNow,
    DateTimeOffset? LastPassingAt,
    TimeSpan ActiveWindow,
    DateTimeOffset AsOfUtc);

/// <summary>Average riders on track in one local weekday and hour. <see cref="DayOfWeek"/> is ISO: 1 = Monday, 7 = Sunday.</summary>
public sealed record FacilityActivityHeatmapCellDTO(int DayOfWeek, int Hour, double AverageRiders);

/// <summary>
/// When a facility's track is busy: for every local weekday and hour, the riders on track (sessions overlapping the
/// hour) averaged over the whole weeks from <see cref="From"/> to <see cref="To"/> (local midnights, as UTC instants).
/// Only cells with riders are listed.
/// </summary>
public sealed record FacilityActivityHeatmapDTO(
    Guid FacilityId,
    string TimeZone,
    int Weeks,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<FacilityActivityHeatmapCellDTO> Cells);

/// <summary>
/// What Statistics knows that needs a facility admin's attention (docs/facility-admin-overview-plan.md, Needs
/// attention). <see cref="LowBatteryTransponders"/>: transponders whose latest session at the facility, started within
/// <see cref="Days"/> days, raised a low battery warning (docs/transponder-battery-warning.md); ids only.
/// <see cref="RecomputeRequests"/>: facility-wide recompute requests still queued for the facility.
/// <see cref="LastPassingAt"/>: the latest session end at the facility, so agent rules can tell an open track.
/// </summary>
public sealed record FacilityAttentionDTO(
    Guid FacilityId,
    int Days,
    IReadOnlyList<Guid> LowBatteryTransponders,
    int RecomputeRequests,
    DateTimeOffset? LastPassingAt,
    DateTimeOffset AsOfUtc);

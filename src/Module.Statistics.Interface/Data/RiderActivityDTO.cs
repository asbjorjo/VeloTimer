namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// A rider's riding per calendar bucket (docs/rider-overview-plan.md): the sessions listed on their session pages
/// (at least one valid result), counted in the bucket their first passing falls in. Buckets follow the local
/// calendar of <paramref name="TimeZone"/>; weeks start on Monday. Distance is metres.
/// </summary>
/// <param name="Bucket"><c>day</c>, <c>week</c> or <c>month</c>.</param>
/// <param name="TimeZone">The IANA zone the buckets follow.</param>
/// <param name="Buckets">Every bucket from the one holding <c>from</c> up to the one holding <c>to</c>, oldest first;
/// empty buckets included.</param>
public sealed record RiderActivitySeriesDTO(string Bucket, string TimeZone, IReadOnlyList<RiderActivityBucketDTO> Buckets);

/// <summary>One calendar bucket of a rider's riding.</summary>
/// <param name="Start">The local start of the bucket, as a UTC instant.</param>
/// <param name="End">The local start of the next bucket, as a UTC instant.</param>
/// <param name="Sessions">Sessions that started in the bucket.</param>
/// <param name="DistanceMetres">Their distance.</param>
/// <param name="MovingTime">Their moving time (pauses of two minutes or more left out).</param>
/// <param name="TimeOnTrack">Their time from first to last passing.</param>
public sealed record RiderActivityBucketDTO(
    DateTimeOffset Start,
    DateTimeOffset End,
    int Sessions,
    double DistanceMetres,
    TimeSpan MovingTime,
    TimeSpan TimeOnTrack);

/// <summary>Bucket names of <see cref="RiderActivitySeriesDTO"/>.</summary>
public static class RiderActivityBuckets
{
    public const string Day = "day";
    public const string Week = "week";
    public const string Month = "month";

    /// <summary>The most buckets one read returns.</summary>
    public const int MaxBuckets = 100;
}

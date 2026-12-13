using System.Text.Json.Serialization;

namespace VeloTime.Module.Facilities.Interface.Sports;

/// <summary>
/// The sport a facility runs (docs/multi-sport-plan.md). One sport per facility at any instant; behaviour switches on
/// the value, so the set is closed and every value has code defaults in <see cref="SportProfiles"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SportType>))]
public enum SportType
{
    TrackCycling,
    RoadCircuitCycling,
    Bmx,
    MountainBike,
    LongTrackSkating,
    ShortTrackSkating,
    InlineSkating,
    Running,
    Other
}

/// <summary>The result a sport shows first.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PrimaryMetric>))]
public enum PrimaryMetric
{
    /// <summary>Speed first, as track cycling does today.</summary>
    Speed,
    /// <summary>Lap time first, speed beside it (speed skating).</summary>
    LapTime,
    /// <summary>Time per distance (running); needs a pace unit preference before it is used.</summary>
    Pace
}

/// <summary>Code defaults of a sport. A facility's sport assignment may override the session gap and the metric.</summary>
/// <param name="DernyPacing">Whether a derny paces riders in this sport, so derny-paced times leave the Hall of Fame.</param>
public sealed record SportProfile(SportType Sport, PrimaryMetric PrimaryMetric, TimeSpan SessionGap, bool DernyPacing);

public static class SportProfiles
{
    /// <summary>The sport of time no assignment covers, and of facilities created without one: today's behaviour.</summary>
    public const SportType DefaultSport = SportType.TrackCycling;

    /// <summary>Today's session gap (Statistics:Recompute:SessionGap); skating is tuned in phase 4.</summary>
    public static readonly TimeSpan DefaultSessionGap = TimeSpan.FromHours(1);

    /// <summary>Shortest and longest session gap a facility may set.</summary>
    public static readonly TimeSpan MinimumSessionGap = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaximumSessionGap = TimeSpan.FromHours(24);

    public static SportProfile For(SportType sport) => sport switch
    {
        SportType.TrackCycling => new(sport, PrimaryMetric.Speed, DefaultSessionGap, DernyPacing: true),
        SportType.LongTrackSkating or SportType.ShortTrackSkating => new(sport, PrimaryMetric.LapTime, DefaultSessionGap, DernyPacing: false),
        _ => new(sport, PrimaryMetric.Speed, DefaultSessionGap, DernyPacing: false)
    };

    public static bool IsKnown(SportType sport) => Enum.IsDefined(sport);
    public static bool IsKnown(PrimaryMetric metric) => Enum.IsDefined(metric);
}

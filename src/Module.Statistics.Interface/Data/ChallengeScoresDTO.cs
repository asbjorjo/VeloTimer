namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>What a challenge ranks riders by (docs/challenges-plan.md "Metrics").</summary>
public enum ChallengeScoreMetric
{
    /// <summary>Laps completed.</summary>
    Laps = 0,
    /// <summary>Metres ridden in completed laps.</summary>
    Distance = 1,
    /// <summary>Days, in the request's time zone, with a completed lap.</summary>
    ActiveDays = 2,
    /// <summary>The shortest time for one statistics item, in seconds. Lower is better.</summary>
    BestTime = 3
}

/// <param name="StatisticsItemId">The item of <see cref="ChallengeScoreMetric.BestTime"/>; null for the lap metrics.</param>
/// <param name="FacilityIds">The facilities that count, exactly as given: subscriptions are the caller's concern.</param>
/// <param name="From">Results that end from this instant count.</param>
/// <param name="To">Results that end before this instant count.</param>
/// <param name="TimeZone">IANA zone days are counted in.</param>
/// <param name="ExcludeDernyPaced">Leave derny-paced results out of the best time. Laps always count. Periods a facility keeps off leaderboards never count for a best time.</param>
/// <param name="RiderIds">The riders to score, private ones included; null for every rider with public statistics.</param>
public sealed record ChallengeScoresRequest(ChallengeScoreMetric Metric, Guid? StatisticsItemId, IReadOnlyList<Guid> FacilityIds,
    DateTimeOffset From, DateTimeOffset To, string TimeZone, bool ExcludeDernyPaced = false, IReadOnlyList<Guid>? RiderIds = null);

/// <param name="ItemName">The scored item: the lap item for the lap metrics; null when the facilities have none.</param>
/// <param name="RecomputePending">Recomputes that can change these scores were queued when the read started.</param>
/// <param name="Riders">Riders with a result, in no particular order.</param>
public sealed record ChallengeScoresDTO(string? ItemName, bool RecomputePending, IReadOnlyList<ChallengeRiderScoreDTO> Riders);

/// <param name="Score">Laps, metres, days or seconds, by the metric.</param>
/// <param name="Laps">Null for a best time.</param>
/// <param name="DistanceMetres">Null for a best time.</param>
/// <param name="ResultAt">When the best time was ridden; null for the lap metrics.</param>
/// <param name="IsPublic">Whether the rider's statistics are public. Private riders must not be listed or ranked.</param>
public sealed record ChallengeRiderScoreDTO(Guid RiderId, double Score, long? Laps, double? DistanceMetres, DateTimeOffset? ResultAt,
    bool IsPublic);

/// <summary>A statistics item a challenge can be ranked by.</summary>
public sealed record ChallengeItemDTO(Guid Id, string Name);

public sealed record ChallengeRiderNamesRequest(IReadOnlyList<Guid> RiderIds);

/// <summary>A rider's current display name, for lists of stored rider ids.</summary>
public sealed record ChallengeRiderNameDTO(Guid RiderId, string Name, bool IsPublic);

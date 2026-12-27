using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.Module.Challenges.Interface;

/// <summary>A published challenge as riders see it.</summary>
/// <param name="ItemName">The best-time item's name, once known.</param>
/// <param name="Goals">In the metric's unit, easiest first.</param>
/// <param name="PlacementTrophies">First, second and third get a trophy.</param>
/// <param name="SettlesAt">When the result is planned to be final; null when it is on hold, final or cancelled.</param>
/// <param name="StandingsAt">When the standings were last read; null before the first reading.</param>
/// <param name="RiderCount">Riders who have joined or, when everyone takes part, riders with a score.</param>
/// <param name="Progress">The rider's own part in it; null when they take no part.</param>
public sealed record RiderChallengeDTO(
    Guid Id,
    ChallengeState State,
    ChallengeTextDTO English,
    ChallengeTextDTO Norwegian,
    SportType Sport,
    bool AllFacilities,
    IReadOnlyList<ChallengeFacilityDTO> Facilities,
    ChallengeMetric Metric,
    string? ItemName,
    DateTimeOffset From,
    DateTimeOffset To,
    string TimeZone,
    ChallengeEnrolment Enrolment,
    IReadOnlyList<double> Goals,
    bool PlacementTrophies,
    DateTimeOffset? SettlesAt,
    DateTimeOffset? FinalAt,
    DateTimeOffset? StandingsAt,
    int RiderCount,
    ChallengeProgressDTO? Progress);

/// <param name="JoinedAt">Null when everyone takes part.</param>
/// <param name="Score">Laps, metres, days or seconds, by the metric; null until the rider has one.</param>
/// <param name="Rank">Null without a score, and for a rider with private statistics.</param>
/// <param name="GoalLevel">The highest goal reached, from 1; 0 for none.</param>
/// <param name="NextRank">The nearest place ahead; null for the leader and riders without a rank.</param>
/// <param name="NextRankScore">The score of that place.</param>
public sealed record ChallengeProgressDTO(
    DateTimeOffset? JoinedAt,
    double? Score,
    int? Rank,
    int GoalLevel,
    int? NextRank,
    double? NextRankScore);

/// <param name="IsFinal">The frozen result rather than the current standing.</param>
/// <param name="PrivateRiderCount">Riders with a score who are not listed.</param>
public sealed record ChallengeRankingDTO(
    bool IsFinal,
    DateTimeOffset? At,
    int RiderCount,
    int PrivateRiderCount,
    IReadOnlyList<ChallengeRankingRowDTO> Rows);

/// <summary>A place in a challenge. Without the rider's id, as in the other public results.</summary>
public sealed record ChallengeRankingRowDTO(int Rank, string RiderName, bool IsMe, double Score, int GoalLevel);

/// <summary>A trophy as it was given; nothing that happens later changes it.</summary>
/// <param name="Level">The goal level or the place, from 1.</param>
/// <param name="Rank">Null when the rider's statistics were private.</param>
/// <param name="GoalTarget">The goal reached, in the metric's unit; null for a place.</param>
/// <param name="Artwork">The built-in picture, such as <c>laps-gold</c> or <c>distance-goal-2</c>.</param>
public sealed record RiderTrophyDTO(
    Guid Id,
    Guid ChallengeId,
    ChallengeTrophyKind Kind,
    int Level,
    string EnglishName,
    string NorwegianName,
    IReadOnlyList<string> Places,
    DateTimeOffset From,
    DateTimeOffset To,
    string TimeZone,
    ChallengeMetric Metric,
    string? ItemName,
    double Score,
    int? Rank,
    double? GoalTarget,
    string Artwork,
    DateTimeOffset AwardedAt);

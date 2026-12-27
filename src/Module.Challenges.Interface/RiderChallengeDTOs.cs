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
/// <param name="Teams">Null when riders compete on their own.</param>
/// <param name="TeamCount">Teams with at least one member.</param>
/// <param name="PreviousTeam">The team the rider was on in the challenge this one was copied from, and is on again by joining now; otherwise null.</param>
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
    ChallengeProgressDTO? Progress,
    ChallengeTeamRulesDTO? Teams,
    int TeamCount,
    string? PreviousTeam);

/// <param name="JoinedAt">Null when everyone takes part.</param>
/// <param name="Score">Laps, metres, days or seconds, by the metric; null until the rider has one.</param>
/// <param name="Rank">Null without a score, and for a rider with private statistics.</param>
/// <param name="GoalLevel">The highest goal reached, from 1; 0 for none.</param>
/// <param name="NextRank">The nearest place ahead; null for the leader and riders without a rank.</param>
/// <param name="NextRankScore">The score of that place.</param>
/// <param name="Team">The rider's team; null without one.</param>
public sealed record ChallengeProgressDTO(
    DateTimeOffset? JoinedAt,
    double? Score,
    int? Rank,
    int GoalLevel,
    int? NextRank,
    double? NextRankScore,
    ChallengeTeamProgressDTO? Team);

/// <param name="Score">By the metric, as a rider's; null until the team has one that counts.</param>
/// <param name="Rank">Null without a score.</param>
/// <param name="GoalLevel">The highest of the teams' goals reached, from 1; 0 for none.</param>
public sealed record ChallengeTeamProgressDTO(string Name, int MemberCount, double? Score, int? Rank, int GoalLevel);

/// <param name="IsFinal">The frozen result rather than the current standing.</param>
/// <param name="PrivateRiderCount">Riders with a score who are not listed.</param>
/// <param name="Rows">Empty when only teams are ranked.</param>
/// <param name="Teams">Best first; empty when riders compete on their own. From the start without teams nobody is on.</param>
public sealed record ChallengeRankingDTO(
    bool IsFinal,
    DateTimeOffset? At,
    int RiderCount,
    int PrivateRiderCount,
    IReadOnlyList<ChallengeRankingRowDTO> Rows,
    IReadOnlyList<ChallengeTeamRankingRowDTO> Teams);

/// <summary>A team in the ranking. Those without a score come last and have no rank.</summary>
/// <param name="GoalLevel">The highest of the teams' goals reached, from 1; 0 for none.</param>
public sealed record ChallengeTeamRankingRowDTO(int? Rank, string Name, int MemberCount, bool IsMine, double? Score, int GoalLevel);

/// <summary>A place in a challenge. Without the rider's id, as in the other public results.</summary>
public sealed record ChallengeRankingRowDTO(int Rank, string RiderName, bool IsMe, double Score, int GoalLevel);

/// <summary>A trophy as it was given; nothing that happens later changes it.</summary>
/// <param name="Level">The goal level or the place, from 1.</param>
/// <param name="Score">The rider's, or for a trophy won with a team the team's.</param>
/// <param name="Rank">Null when the rider's statistics were private.</param>
/// <param name="GoalTarget">The goal reached, in the metric's unit; null for a place.</param>
/// <param name="TeamName">The team it was won with, by its name then; null for a rider's own trophy.</param>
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
    DateTimeOffset AwardedAt,
    string? TeamName);

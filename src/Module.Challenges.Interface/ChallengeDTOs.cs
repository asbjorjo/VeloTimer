using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.Module.Challenges.Interface;

/// <summary>What a challenge ranks by. The numbers are stored and sent; never reuse one.</summary>
public enum ChallengeMetric
{
    Laps = 0,
    /// <summary>Metres ridden in completed laps.</summary>
    Distance = 1,
    /// <summary>Days with a lap, in the challenge's time zone.</summary>
    ActiveDays = 2,
    /// <summary>Best time for one statistics item, in seconds. Lower is better.</summary>
    BestTime = 3
}

public enum ChallengeEnrolment
{
    /// <summary>Riders join; private riders may too, and are never listed or ranked.</summary>
    Join = 0,
    /// <summary>Every rider with public statistics takes part.</summary>
    Everyone = 1
}

/// <summary>Where a challenge is between draft and trophies (docs/challenges-plan.md "From start to trophy").</summary>
public enum ChallengeState
{
    Draft = 0,
    Upcoming = 1,
    Running = 2,
    /// <summary>Ended; late passings and corrections still count.</summary>
    Settling = 3,
    /// <summary>Result frozen, trophies given.</summary>
    Final = 4,
    Cancelled = 5
}

public enum ChallengeTrophyKind
{
    /// <summary>The highest goal level the rider reached.</summary>
    Goal = 0,
    /// <summary>First, second or third.</summary>
    Placement = 1
}

public sealed record ChallengeTextDTO(string Name, string? Description);

/// <summary>Everything an admin sets on a challenge.</summary>
/// <param name="AllFacilities">Every facility of the sport with an active Website subscription, instead of <paramref name="FacilityIds"/>.</param>
/// <param name="From">Rides that end from this instant count.</param>
/// <param name="To">Rides that end before this instant count.</param>
/// <param name="TimeZone">IANA zone the period is shown and active days are counted in.</param>
/// <param name="Goals">Up to three goals in the metric's unit (laps, metres, days, seconds), easiest first.</param>
/// <param name="PlacementTrophies">Trophies for first, second and third.</param>
/// <param name="SettlingHours">Hours from the end, or from publishing when that is later, until the result is final.</param>
public sealed record ChallengeDraftDTO(
    ChallengeTextDTO English,
    ChallengeTextDTO Norwegian,
    SportType Sport,
    bool AllFacilities,
    IReadOnlyList<Guid> FacilityIds,
    ChallengeMetric Metric,
    Guid? StatisticsItemId,
    DateTimeOffset From,
    DateTimeOffset To,
    string TimeZone,
    ChallengeEnrolment Enrolment,
    IReadOnlyList<double> Goals,
    bool PlacementTrophies,
    int SettlingHours);

public sealed record UpdateChallengeRequest(long ExpectedVersion, ChallengeDraftDTO Challenge);

/// <param name="Reason">Kept in the challenge's history.</param>
public sealed record ChallengeActionRequest(long ExpectedVersion, string? Reason = null);

public sealed record WithdrawTrophyRequest(string Reason);

public sealed record ChallengeFacilityDTO(Guid Id, string Name);

public sealed record ChallengeSummaryDTO(
    Guid Id,
    long Version,
    ChallengeState State,
    string EnglishName,
    string NorwegianName,
    bool AllFacilities,
    IReadOnlyList<ChallengeFacilityDTO> Facilities,
    ChallengeMetric Metric,
    DateTimeOffset From,
    DateTimeOffset To,
    string TimeZone,
    bool IsHeld,
    bool IsArchived,
    DateTimeOffset UpdatedAt);

/// <param name="Facilities">The chosen facilities; for a final challenge at all facilities, the ones that counted.</param>
/// <param name="ItemName">The best-time item's name, once known.</param>
/// <param name="SettlesAt">When the result becomes final unless held; null for a draft or cancelled challenge.</param>
/// <param name="FinishRequested">An admin asked to end the settling early; the result is final as soon as nothing is queued.</param>
/// <param name="StandingsAt">When the standings were last read.</param>
/// <param name="StandingsProblem">A <see cref="ChallengeProblems"/> code when the last read failed.</param>
/// <param name="RecomputePending">Statistics still had corrections queued, which holds back the final result.</param>
public sealed record ChallengeAdministrationDTO(
    Guid Id,
    long Version,
    ChallengeState State,
    ChallengeDraftDTO Challenge,
    IReadOnlyList<ChallengeFacilityDTO> Facilities,
    string? ItemName,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? SettlesAt,
    DateTimeOffset? FinalAt,
    bool IsHeld,
    string? HoldReason,
    bool FinishRequested,
    bool IsArchived,
    DateTimeOffset? StandingsAt,
    string? StandingsProblem,
    bool RecomputePending,
    DateTimeOffset UpdatedAt,
    string? UpdatedBy);

/// <param name="IsFinal">The frozen result rather than the current standing.</param>
/// <param name="RiderCount">Every rider with a score, private riders included.</param>
/// <param name="PrivateRiderCount">Riders with a score who are not listed.</param>
public sealed record ChallengeStandingsDTO(
    bool IsFinal,
    DateTimeOffset? At,
    int RiderCount,
    int PrivateRiderCount,
    IReadOnlyList<ChallengeStandingRowDTO> Rows);

/// <param name="Score">Laps, metres, days or seconds, by the metric.</param>
/// <param name="GoalLevel">The highest goal reached, from 1; 0 for none.</param>
public sealed record ChallengeStandingRowDTO(
    int Rank,
    Guid RiderId,
    string RiderName,
    double Score,
    long? Laps,
    double? DistanceMetres,
    DateTimeOffset? ResultAt,
    int GoalLevel);

/// <param name="RiderId">Null, as the name, when the rider's statistics are private.</param>
/// <param name="Level">The goal level or the place, from 1.</param>
/// <param name="WithdrawnReason">For platform admins only: it can say who a private rider is.</param>
public sealed record ChallengeTrophyDTO(
    Guid Id,
    Guid? RiderId,
    string? RiderName,
    ChallengeTrophyKind Kind,
    int Level,
    double Score,
    DateTimeOffset AwardedAt,
    DateTimeOffset? WithdrawnAt,
    string? WithdrawnReason);

/// <param name="Action">A <see cref="ChallengeActions"/> value.</param>
/// <param name="Actor">Who did it; null for VeloTime itself.</param>
public sealed record ChallengeHistoryEntryDTO(DateTimeOffset At, string Action, string? Actor, string? Detail);

/// <summary>What the history records.</summary>
public static class ChallengeActions
{
    public const string Created = "created";
    public const string Updated = "updated";
    public const string Published = "published";
    public const string Cancelled = "cancelled";
    public const string Held = "held";
    public const string Released = "released";
    public const string FinishRequested = "finish_requested";
    public const string Finalised = "finalised";
    public const string Archived = "archived";
    public const string Restored = "restored";
    public const string TrophyWithdrawn = "trophy_withdrawn";
}

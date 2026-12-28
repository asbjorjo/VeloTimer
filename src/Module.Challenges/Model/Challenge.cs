using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.Module.Challenges.Model;

/// <summary>What is stored; the rest of <see cref="ChallengeState"/> follows from the clock.</summary>
public enum ChallengeStatus
{
    Draft,
    Published,
    Final,
    Cancelled
}

public sealed class Challenge
{
    public Guid Id { get; init; }
    public required string EnglishName { get; set; }
    public string? EnglishDescription { get; set; }
    public required string NorwegianName { get; set; }
    public string? NorwegianDescription { get; set; }
    public SportType Sport { get; set; }
    public bool AllFacilities { get; set; }
    public ChallengeMetric Metric { get; set; }
    public Guid? StatisticsItemId { get; set; }
    /// <summary>The item's name when the standings were last read, so trophies carry it.</summary>
    public string? ItemName { get; set; }
    public DateTime FromUtc { get; set; }
    public DateTime ToUtc { get; set; }
    public required string TimeZone { get; set; }
    public ChallengeEnrolment Enrolment { get; set; }
    public bool PlacementTrophies { get; set; }
    public int SettlingHours { get; set; }
    /// <summary>Null when riders compete on their own.</summary>
    public ChallengeTeamRule? TeamRule { get; set; }
    public int? TeamBestMembers { get; set; }
    public int? TeamMaximumMembers { get; set; }
    /// <summary>Riders score for their team and their goals, and are not ranked themselves.</summary>
    public bool TeamsOnly { get; set; }
    /// <summary>Goals for a team's score, easiest first, in the metric's unit.</summary>
    public double[] TeamGoals { get; set; } = [];

    public ChallengeStatus Status { get; set; }
    public DateTime? PublishedAtUtc { get; set; }
    /// <summary>When the rules last changed for riders: at publishing, or by a change before the start.</summary>
    public DateTime? RulesSetAtUtc { get; set; }
    public DateTime? HeldAtUtc { get; set; }
    public string? HoldReason { get; set; }
    public DateTime? FinishRequestedAtUtc { get; set; }
    public DateTime? FinalAtUtc { get; set; }
    public DateTime? ArchivedAtUtc { get; set; }

    /// <summary>When a worker may next read the standings. Pushed ahead by the worker that takes the challenge.</summary>
    public DateTime? RefreshDueAtUtc { get; set; }
    public DateTime? StandingsAtUtc { get; set; }
    public string? StandingsProblem { get; set; }
    public bool RecomputePending { get; set; }

    /// <summary>Counts admin changes and the final result, not standings. Guards against overwriting someone's change.</summary>
    public long Version { get; set; } = 1;
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }

    public List<ChallengeFacility> Facilities { get; set; } = [];
    public List<ChallengeGoal> Goals { get; set; } = [];

    /// <summary>Teams are made until the start; from then on only an admin changes them.</summary>
    public bool TeamsLockedAt(DateTime nowUtc) => nowUtc >= FromUtc;

    /// <summary>When the result may become final; publishing late, or moving the period into the past, still
    /// leaves the whole settling time.</summary>
    public DateTime? SettlesAtUtc => RulesSetAtUtc is { } set ? (set > ToUtc ? set : ToUtc).AddHours(SettlingHours) : null;

    public ChallengeState StateAt(DateTime nowUtc) => Status switch
    {
        ChallengeStatus.Draft => ChallengeState.Draft,
        ChallengeStatus.Final => ChallengeState.Final,
        ChallengeStatus.Cancelled => ChallengeState.Cancelled,
        _ => nowUtc < FromUtc ? ChallengeState.Upcoming : nowUtc < ToUtc ? ChallengeState.Running : ChallengeState.Settling
    };
}

/// <summary>A facility that counts: chosen by an admin or, for a challenge at all facilities, the ones counted so far.</summary>
public sealed class ChallengeFacility
{
    public Guid ChallengeId { get; init; }
    public Guid FacilityId { get; init; }
    /// <summary>The name when last read, so a removed facility still has one.</summary>
    public required string Name { get; set; }
}

public sealed class ChallengeGoal
{
    public Guid ChallengeId { get; init; }
    /// <summary>1 is the easiest.</summary>
    public int Level { get; init; }
    /// <summary>In the metric's unit. Reached at or above it; for a best time, at or below.</summary>
    public double Target { get; set; }
}

public sealed class ChallengeParticipant
{
    public Guid ChallengeId { get; init; }
    public Guid UserId { get; init; }
    /// <summary>Names the rider within the challenge to team members and admins, who must not learn a private rider's user id.</summary>
    public Guid Id { get; init; }
    public DateTime JoinedAtUtc { get; set; }
    public DateTime? LeftAtUtc { get; set; }
    /// <summary>Null without a team, and always once the rider has left.</summary>
    public Guid? TeamId { get; set; }
}

/// <summary>
/// A team in one challenge. Its standing follows from the members' scores whenever those or the members change, and stays as
/// it is once the challenge is final.
/// </summary>
public sealed class ChallengeTeam
{
    public Guid Id { get; init; }
    public Guid ChallengeId { get; init; }
    public required string Name { get; set; }
    /// <summary>The name as it is compared, so "Red" and "RED" are the same.</summary>
    public required string NameKey { get; set; }
    /// <summary>Null while a team an admin made has no members.</summary>
    public Guid? CaptainUserId { get; set; }
    /// <summary>
    /// What the invite link carries. Kept readable, unlike an access invite: it only lets someone into this team before the
    /// start, and the captain needs the same link again for the next member.
    /// </summary>
    public required string InviteToken { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    /// <summary>Null until enough members have a score.</summary>
    public double? Score { get; set; }
    public int? Rank { get; set; }
    public int GoalLevel { get; set; }
    /// <summary>The team this one was copied from: its members come back here when they join before the start.</summary>
    public Guid? CopiedFromTeamId { get; init; }
}

/// <summary>One rider's place in a challenge.</summary>
public abstract class ChallengeStanding
{
    public Guid ChallengeId { get; init; }
    public Guid UserId { get; init; }
    /// <summary>Null for a rider with private statistics, who is not ranked.</summary>
    public int? Rank { get; set; }
    public double Score { get; set; }
    public long? Laps { get; set; }
    public double? DistanceMetres { get; set; }
    public DateTime? ResultAtUtc { get; set; }
    public int GoalLevel { get; set; }
}

/// <summary>The current standing, replaced on every refresh.</summary>
public sealed class ChallengeScore : ChallengeStanding;

/// <summary>The frozen result. Written once and never changed.</summary>
public sealed class ChallengeResult : ChallengeStanding;

/// <summary>
/// A stored copy of what the rider achieved, so nothing that happens later (a recompute, a renamed or removed facility, an
/// ended subscription) changes it. Withdrawing keeps the row.
/// </summary>
public sealed class Trophy
{
    public Guid Id { get; init; }
    public Guid ChallengeId { get; init; }
    public Guid UserId { get; init; }
    public ChallengeTrophyKind Kind { get; init; }
    /// <summary>The goal level or the place, from 1.</summary>
    public int Level { get; init; }
    public required string EnglishName { get; init; }
    public required string NorwegianName { get; init; }
    public required string[] Places { get; init; }
    public DateTime FromUtc { get; init; }
    public DateTime ToUtc { get; init; }
    public required string TimeZone { get; init; }
    public ChallengeMetric Metric { get; init; }
    public string? ItemName { get; init; }
    /// <summary>The team it was won with, by its name then; null for a rider's own trophy.</summary>
    public string? TeamName { get; init; }
    /// <summary>The rider's or, for a team's place, the team's.</summary>
    public double Score { get; init; }
    /// <summary>The rider's or the team's rank; null for a private rider's own trophy.</summary>
    public int? Rank { get; init; }
    /// <summary>The goal of the level reached; null for a placement.</summary>
    public double? GoalTarget { get; init; }
    /// <summary>The built-in artwork drawn for it, such as <c>laps-gold</c> or <c>distance-goal-2</c>.</summary>
    public required string Artwork { get; init; }
    public DateTime AwardedAtUtc { get; init; }
    /// <summary>When a worker may next tell the rider about it; null once they were told.</summary>
    public DateTime? NoticeDueAtUtc { get; set; }
    public DateTime? WithdrawnAtUtc { get; set; }
    public string? WithdrawnBy { get; set; }
    public string? WithdrawnReason { get; set; }
}

/// <summary>One thing that happened to a challenge. Never changed or removed, except with a deleted draft.</summary>
public sealed class ChallengeAudit
{
    public long Id { get; init; }
    public Guid ChallengeId { get; init; }
    public DateTime AtUtc { get; init; }
    public required string Action { get; init; }
    /// <summary>Null when VeloTime did it.</summary>
    public string? Actor { get; init; }
    public string? Detail { get; init; }
}

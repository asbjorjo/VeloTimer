namespace VeloTime.Module.Challenges.Interface;

/// <summary>A rider's own team in a challenge.</summary>
/// <param name="IsCaptain">The caller may rename the team, invite and remove members, until the challenge starts.</param>
/// <param name="IsLocked">The challenge has started: only an admin can change the team.</param>
/// <param name="InviteToken">What the invite link carries; for the captain only, and null once locked.</param>
/// <param name="Score">Laps, metres, days or seconds, by the metric; null until the team has one that counts.</param>
/// <param name="Rank">Null without a score.</param>
public sealed record ChallengeTeamDTO(
    string Name,
    int MaximumMembers,
    bool IsCaptain,
    bool IsLocked,
    string? InviteToken,
    double? Score,
    int? Rank,
    IReadOnlyList<ChallengeTeamMemberDTO> Members);

/// <param name="Id">Names the member in this challenge only; not a rider id.</param>
/// <param name="Name">Null, as the score, when the member's statistics are private; one's own is always there.</param>
/// <param name="Counts">The score is part of the team's.</param>
public sealed record ChallengeTeamMemberDTO(Guid Id, string? Name, bool IsCaptain, bool IsMe, double? Score, bool Counts);

public sealed record ChallengeTeamNameRequest(string Name);

public sealed record ChallengeTeamTokenRequest(string Token);

/// <summary>The team an invite link leads to.</summary>
public sealed record ChallengeTeamInviteDTO(string Name, int MemberCount, int MaximumMembers);

/// <summary>The teams of a challenge and everyone who has joined it, for an admin.</summary>
/// <param name="Riders">Those without a team first, then by name; private riders have no name.</param>
public sealed record ChallengeTeamsAdministrationDTO(
    IReadOnlyList<ChallengeTeamAdministrationDTO> Teams,
    IReadOnlyList<ChallengeTeamRiderDTO> Riders);

/// <param name="InviteToken">What the team's invite link carries; null once the challenge has started.</param>
public sealed record ChallengeTeamAdministrationDTO(
    Guid Id,
    string Name,
    int MemberCount,
    string? InviteToken,
    double? Score,
    int? Rank);

/// <param name="Id">Names the rider in this challenge only; not a rider id.</param>
/// <param name="Name">Null, as the score, when the rider's statistics are private.</param>
public sealed record ChallengeTeamRiderDTO(Guid Id, string? Name, Guid? TeamId, bool IsCaptain, double? Score);

/// <param name="TeamId">Null to take the rider out of their team.</param>
public sealed record MoveChallengeRiderRequest(Guid? TeamId);

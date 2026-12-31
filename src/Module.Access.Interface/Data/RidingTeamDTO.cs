namespace VeloTime.Module.Access.Interface.Data;

/// <summary>What someone is in a riding team (docs/team-pursuit-plan.md): a rider is timed and shares, a coach only looks.</summary>
public static class RidingTeamRoles
{
    public const string Rider = "rider";
    public const string Coach = "coach";

    public static bool IsKnown(string? role) => role is Rider or Coach;
}

public static class RidingTeamLimits
{
    public const int NameMaxLength = 60;
    public const int Riders = 12;
    public const int Coaches = 6;
    /// <summary>How many teams one person can be in.</summary>
    public const int TeamsPerPerson = 20;
}

/// <summary>
/// Someone in a team. A rider shares from the start of the day of <paramref name="JoinedAt"/>, in the time zone of the track
/// ridden on, but nothing from before <paramref name="SharesAfter"/>: when they last stopped sharing with this team, null if
/// they never did. <paramref name="IsMe"/> marks the caller. With <paramref name="SharesPower"/> the team also sees the rider's
/// power on the efforts they share.
/// </summary>
public sealed record RidingTeamPersonDTO(Guid UserId, string? Name, string Role, bool Manages, DateTimeOffset JoinedAt, DateTimeOffset? SharesAfter, bool IsMe,
    bool SharesPower = false);

/// <summary>
/// A team as one of its people sees it: <paramref name="Role"/> and <paramref name="Manages"/> are the caller's own.
/// <paramref name="RiderLink"/> and <paramref name="CoachLink"/> are the tokens of the links to join with, for managers only.
/// Each works for several people until it is replaced.
/// </summary>
public sealed record RidingTeamDTO(Guid Id, string Name, DateTimeOffset CreatedAt, string Role, bool Manages,
    IReadOnlyList<RidingTeamPersonDTO> People, string? RiderLink, string? CoachLink);

/// <summary>Creates a team its creator manages; with <paramref name="Rides"/> they are one of its riders, else a coach.</summary>
public sealed record CreateRidingTeamRequest(string Name, bool Rides);

public sealed record RenameRidingTeamRequest(string Name);

public sealed record SetRidingTeamManagerRequest(bool Manages);

/// <summary>Whether the caller shows the team their power on the efforts they ride with it.</summary>
public sealed record ShareRidingTeamPowerRequest(bool Shares);

/// <summary>
/// What a team link offers. <paramref name="CurrentRole"/> is the caller's role when they are in the team already, and
/// <paramref name="Full"/> tells that nobody more can join with this link.
/// </summary>
public sealed record RidingTeamInviteDTO(Guid TeamId, string Name, string Role, int Riders, string? CurrentRole, bool Full);

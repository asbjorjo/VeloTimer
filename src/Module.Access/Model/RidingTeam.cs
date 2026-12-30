namespace VeloTime.Module.Access.Model;

/// <summary>
/// A lasting group of riders who look at the efforts they ride together (docs/team-pursuit-plan.md). Unlike an
/// <see cref="AccessInvite"/>, its links work for several people, so managers can read them again: they are kept as they are.
/// </summary>
public class RidingTeam
{
    public Guid Id { get; init; }
    public required string Name { get; set; }
    /// <summary>The token of the link riders join with, until it is replaced.</summary>
    public required string RiderLink { get; set; }
    /// <summary>The token of the link coaches join with, until it is replaced.</summary>
    public required string CoachLink { get; set; }
    public Guid CreatedBy { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? DeletedAt { get; set; }
}

/// <summary>
/// One stay of a person in a team. Coming back, or changing between rider and coach, starts a new one, so what a rider rode
/// while they were not one of its riders is never shared.
/// </summary>
public class RidingTeamPerson
{
    public Guid Id { get; init; }
    public Guid TeamId { get; init; }
    public Guid UserId { get; init; }
    /// <summary>The person's name when they joined, from their token.</summary>
    public string? Name { get; init; }
    /// <summary><c>rider</c> or <c>coach</c>.</summary>
    public required string Role { get; init; }
    /// <summary>Whether they manage the team: its name, links and people.</summary>
    public bool Manages { get; set; }
    public DateTime JoinedAt { get; init; }
    public DateTime? LeftAt { get; set; }
    /// <summary>Who ended the stay: the person, or a manager.</summary>
    public Guid? EndedBy { get; set; }
}

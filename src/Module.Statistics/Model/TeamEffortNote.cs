namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// What a riding team calls one of its rides, and what it wrote about it (docs/team-pursuit-plan.md "Names and notes"). Rides are worked
/// out on every read, so it is kept by time and riders and survives a recompute. The team lives in Access, so there is no foreign key.
/// </summary>
public class TeamEffortNote
{
    public const int MaxName = 80, MaxNote = 1000;

    public Guid Id { get; init; }
    public Guid TeamId { get; init; }
    /// <summary>Halfway through the ride. It belongs to the ride that was going on then.</summary>
    public DateTime At { get; init; }
    /// <summary>Who rode it: two groups of a team can ride at the same time.</summary>
    public List<Guid> Riders { get; set; } = [];
    public string? Name { get; init; }
    public string? Note { get; init; }
    /// <summary>Whose words these are; they go with their profile.</summary>
    public Guid WrittenByUserId { get; init; }
    public DateTime WrittenAt { get; init; }
}

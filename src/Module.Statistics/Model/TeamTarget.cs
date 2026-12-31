namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// The time a riding team aims for over a distance (docs/team-pursuit-plan.md "Target"). One for each distance, for all the team's
/// efforts, so it survives a recompute. The team lives in Access, so there is no foreign key.
/// </summary>
public class TeamTarget
{
    public Guid TeamId { get; init; }
    public int Metres { get; init; }
    public double Seconds { get; set; }
    /// <summary>The opening lap from a standing start; null when every lap is to be the same.</summary>
    public double? OpeningLapSeconds { get; set; }
}

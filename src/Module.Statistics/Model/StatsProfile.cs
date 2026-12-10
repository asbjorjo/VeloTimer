namespace VeloTime.Module.Statistics.Model;

public class StatsProfile
{
    public Guid UserId { get; init; }
    public required string ProfileName { get; set; }
    public bool IsPublic { get; set; } = true;

    /// <summary>
    /// The rider's date of birth, or null when unset. Age-group rankings use only its year (UCI race age). Only the
    /// rider reads it.
    /// </summary>
    public DateOnly? BirthDate { get; set; }

    /// <summary>The rider's ranking category (<c>Female</c> or <c>Male</c>), or null when unset. Only the rider reads it.</summary>
    public string? Gender { get; set; }
}

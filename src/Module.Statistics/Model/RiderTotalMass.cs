namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// What a rider weighs with bike and kit, from a session on until the next entry, for the drag area of their steady efforts
/// (docs/power-analysis-plan.md). Private: only the rider reads or writes it, coaches never see it and it is not exported.
/// </summary>
public class RiderTotalMass
{
    /// <summary>The rider (<see cref="StatsProfile.UserId"/>, no foreign key: a rider may enter it before a profile row exists).</summary>
    public Guid UserId { get; init; }
    /// <summary>UTC start of the session it was entered on.</summary>
    public DateTime ValidFrom { get; init; }
    public double Kilograms { get; init; }
}

namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A statistics item a rider chose to show on their session pages, saved per rider so the choice follows them across
/// devices. <see cref="Order"/> keeps the rider's order. Rows of a deleted item are removed with it.
/// </summary>
public class RiderSessionItemPreference
{
    public Guid UserId { get; init; }
    public Guid StatisticsItemId { get; init; }
    public int Order { get; init; }
}

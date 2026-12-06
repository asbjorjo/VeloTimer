using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Statistics.Model;

public class StatisticsItem
{
    public Guid Id { get; init; }
    /// <summary>Compact surrogate key that derived rows (entries, rollups, reviews) store instead of <see cref="Id"/>.
    /// Database-generated; APIs keep using <see cref="Id"/>.</summary>
    public int Key { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public float Distance { get; set; }
    public StatisticsDistanceMode DistanceMode { get; set; } = StatisticsDistanceMode.Fixed;
    public TimeSpan? MinDuration { get; set; }
    public TimeSpan? MaxDuration { get; set; }
    /// <summary>
    /// The Hall of Fame category this item's times rank in (a URL slug such as <c>200m</c>), or null when it has none.
    /// Unique among items. The lap categories <c>lap</c> and <c>laps</c> are reserved: they come from each facility's
    /// active layout (<see cref="Service.FacilityLaps"/>), not from an item.
    /// </summary>
    public string? HallOfFameCategory { get; set; }
}

using VeloTime.Module.Facilities.Interface.Sports;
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
    /// Unique per sport (an item for all sports counts as its own sport). The lap categories <c>lap</c> and <c>laps</c> are reserved: they come from each facility's
    /// active layout (<see cref="Service.FacilityLaps"/>), not from an item.
    /// </summary>
    public string? HallOfFameCategory { get; set; }

    /// <summary>
    /// The sport whose sessions this item's configurations derive entries in, or null for every sport
    /// (docs/multi-sport-plan.md, item sport filter). A session in another sport yields no entry, counted as a
    /// sport-mismatch rejection. Not dated: a change recomputes all history.
    /// </summary>
    public SportType? Sport { get; set; }
}

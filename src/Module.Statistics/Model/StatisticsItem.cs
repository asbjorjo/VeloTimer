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
}

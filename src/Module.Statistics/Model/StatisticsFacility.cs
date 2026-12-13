namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A facility (owned by the Facilities service) as derived Statistics rows reference it: samples, entries, rollups and
/// reviews store the compact <see cref="Key"/> instead of the facility UUID. Rows are added by the recompute worker the
/// first time it derives at a facility and are never removed.
/// </summary>
public class StatisticsFacility
{
    public short Key { get; set; }
    public Guid Id { get; init; }
}

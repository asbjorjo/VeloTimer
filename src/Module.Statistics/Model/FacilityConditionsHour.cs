namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// Statistics' copy of one hour of a facility's effective atmospheric conditions (docs/atmospheric-conditions-plan.md,
/// "Analysis"), pulled from the Conditions API by <c>ConditionsSyncWorker</c> and replaced whenever Conditions restates
/// the hour. Read only by the session page and the rider analysis, joined by facility and hour; it is never part of
/// derivation, so new or corrected conditions never trigger a recompute. SI units: Pa, K, fraction, kg/m³.
/// </summary>
public class FacilityConditionsHour
{
    public Guid FacilityId { get; init; }
    /// <summary>UTC start of the hour.</summary>
    public DateTime HourStart { get; init; }
    /// <summary><c>Indoor</c> or <c>Outdoor</c>, as Conditions reported it.</summary>
    public string Environment { get; set; } = "Indoor";
    /// <summary>Pressure at the track; null when the facility had no elevation.</summary>
    public double? Pressure { get; set; }
    /// <summary>The temperature riders met; null for a hall without typical values.</summary>
    public double? Temperature { get; set; }
    public double? RelativeHumidity { get; set; }
    /// <summary>Where the temperature and humidity came from (<c>MetForecast</c>, <c>Typical</c>); null when unknown.</summary>
    public string? TemperatureSource { get; set; }
    public double? OutsideTemperature { get; set; }
    public double? OutsideRelativeHumidity { get; set; }
    public double? AirDensity { get; set; }
    /// <summary>The density rests on typical hall values rather than a measurement.</summary>
    public bool AirDensityEstimated { get; set; }
    /// <summary>When the copy last changed.</summary>
    public DateTime SyncedAtUtc { get; set; }
}

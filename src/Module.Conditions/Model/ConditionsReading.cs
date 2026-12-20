namespace VeloTime.Module.Conditions.Model;

/// <summary>
/// The conditions one source gave for one hour at one facility, in SI units: kelvin, pascal, relative humidity as a
/// fraction, m/s, degrees, kg/m³. Values describe the air where the source measures or forecasts it (outside, for MET).
/// </summary>
public class ConditionsReading
{
    public Guid SourceId { get; init; }
    public Guid FacilityId { get; init; }
    /// <summary>The start of the hour the reading describes (UTC).</summary>
    public DateTimeOffset Time { get; init; }
    public double Temperature { get; set; }
    public double RelativeHumidity { get; set; }
    public double PressureSeaLevel { get; set; }
    /// <summary>Pressure at the facility's elevation; null when the facility had no elevation.</summary>
    public double? Pressure { get; set; }
    /// <summary>Density of this air at the facility's elevation; null without elevation.</summary>
    public double? AirDensity { get; set; }
    public double? WindSpeed { get; set; }
    public double? WindFromDirection { get; set; }
    public DateTimeOffset FetchedAt { get; set; }
}

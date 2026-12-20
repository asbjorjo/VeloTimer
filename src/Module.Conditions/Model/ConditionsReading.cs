namespace VeloTime.Module.Conditions.Model;

/// <summary>
/// The conditions one source gave for one hour at one facility, in SI units: kelvin, pascal, relative humidity as a
/// fraction, m/s, degrees, kg/m³. Values describe the air where the source measures or forecasts it (outside, for MET).
/// MET rows are hourly and always carry temperature, humidity and sea-level pressure. Facility sensor rows
/// (<see cref="Interface.ConditionsSourceKind.FacilitySensor"/>) are per reading, carry what the sensor measures and the
/// measured <see cref="Pressure"/>, and become hourly means (<see cref="RolledUp"/>) after 30 days.
/// </summary>
public class ConditionsReading
{
    public Guid SourceId { get; init; }
    public Guid FacilityId { get; init; }
    /// <summary>The start of the hour the reading describes (UTC); for sensors the time of the reading.</summary>
    public DateTimeOffset Time { get; init; }
    public double? Temperature { get; set; }
    public double? RelativeHumidity { get; set; }
    /// <summary>Sea-level pressure, for sources that report it (MET).</summary>
    public double? PressureSeaLevel { get; set; }
    /// <summary>
    /// Pressure at the facility's elevation: derived from <see cref="PressureSeaLevel"/> for MET (null when the facility
    /// had no elevation), as measured for sensors.
    /// </summary>
    public double? Pressure { get; set; }
    /// <summary>Density of this air at the facility's elevation; null when a value it needs is missing.</summary>
    public double? AirDensity { get; set; }
    public double? WindSpeed { get; set; }
    public double? WindFromDirection { get; set; }
    public DateTimeOffset FetchedAt { get; set; }
    /// <summary>A sensor's hourly mean that replaced its readings of that hour once they were 30 days old.</summary>
    public bool RolledUp { get; set; }
}

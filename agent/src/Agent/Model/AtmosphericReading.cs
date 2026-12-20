namespace VeloTime.Agent.Model;

/// <summary>
/// One reading of an atmospheric sensor at the track, sent to the platform as <c>AtmosphericReadingV1</c>
/// (docs/atmospheric-conditions-plan.md, phase 4). SI units: kelvin, relative humidity as a fraction (0..1), pascal as
/// measured (not reduced to sea level). Leave out what the sensor does not measure.
/// </summary>
public class AtmosphericReading : IModel
{
    /// <summary>When the sensor measured, UTC.</summary>
    public required DateTime Time { get; init; }
    /// <summary>The sensor within this agent; keep it the same across restarts.</summary>
    public required string SensorId { get; init; }
    /// <summary>One of <see cref="Interface.AtmosphericSensorPlacements"/>.</summary>
    public required string Placement { get; init; }
    public double? Temperature { get; init; }
    public double? RelativeHumidity { get; init; }
    public double? Pressure { get; init; }
}

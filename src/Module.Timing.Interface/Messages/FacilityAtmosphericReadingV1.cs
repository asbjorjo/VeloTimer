namespace VeloTime.Module.Timing.Interface.Messages;

/// <summary>
/// An atmospheric sensor reading from an agent's sensor, with the facility the agent's installation served at
/// <paramref name="Time"/> (docs/atmospheric-conditions-plan.md, phase 4). Timing forwards each
/// <c>AtmosphericReadingV1</c> from a registered agent on <c>velotime-timing</c> through its outbox; Conditions stores it.
/// SI units: <paramref name="Temperature"/> in kelvin, <paramref name="RelativeHumidity"/> as a fraction (0..1),
/// <paramref name="Pressure"/> in pascal as measured. Values outside physical ranges arrive as null, and at least one
/// value is set. <paramref name="Placement"/> is <c>Indoor</c> or <c>Outdoor</c>. The installation, sensor and time
/// identify the reading, so redelivery is idempotent.
/// </summary>
public sealed record FacilityAtmosphericReadingV1(
    Guid FacilityId,
    Guid InstallationId,
    string SensorId,
    string Placement,
    DateTime Time,
    double? Temperature,
    double? RelativeHumidity,
    double? Pressure);

using System.Diagnostics.Metrics;

namespace VeloTime.Module.Conditions;

/// <summary>The <c>VeloTime.Module.Conditions</c> meter.</summary>
public static class ConditionsInstrumentation
{
    public const string Name = "VeloTime.Module.Conditions";
    private static readonly Meter Meter = new(Name);

    /// <summary>MET forecast requests by result: updated, not_modified, failed.</summary>
    public static readonly Counter<long> Fetches = Meter.CreateCounter<long>("velotime.conditions.met.fetches", "{request}",
        "MET Locationforecast requests by result.");

    /// <summary>Frost observation requests by result: stored, empty, failed.</summary>
    public static readonly Counter<long> ObservationFetches = Meter.CreateCounter<long>("velotime.conditions.frost.fetches", "{request}",
        "MET Frost observation requests by result.");
    /// <summary>Facility sensor readings received, by result: stored, unchanged (a redelivery).</summary>
    public static readonly Counter<long> SensorReadings = Meter.CreateCounter<long>("velotime.conditions.sensor.readings", "{reading}",
        "Facility sensor readings received by result.");
}

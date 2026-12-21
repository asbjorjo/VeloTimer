using VeloTime.Agent.Model;

namespace VeloTime.Agent.Atmosphere;

/// <summary>
/// A temperature, humidity or pressure sensor at the track (docs/atmospheric-conditions-plan.md, phase 4), for example
/// a BME280 on the agent's computer or a weather station the agent can read. Register implementations as singletons
/// with <c>services.AddSingleton&lt;IAtmosphericSensor, MySensor&gt;()</c>; the library then reads each one every
/// <see cref="AtmosphericSensorOptions.Interval"/>, sends the readings with the agent's other messages and advertises
/// <see cref="Interface.AgentCapabilities.AtmosphericSensor"/>. Agents that receive readings on their own schedule can call
/// <see cref="Service.MessagingService.SendEventAsync(AtmosphericReading, CancellationToken)"/> instead.
/// </summary>
public interface IAtmosphericSensor
{
    /// <summary>
    /// Reads the sensor now. Return null when it has nothing to report (warming up, disconnected); a thrown exception is
    /// logged and the sensor is read again next time.
    /// </summary>
    Task<AtmosphericReading?> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Settings of the <c>Agent:AtmosphericSensor</c> section.</summary>
public sealed class AtmosphericSensorOptions
{
    public const string Section = "Agent:AtmosphericSensor";

    /// <summary>How often registered sensors are read; at least 10 seconds. Default one minute.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);
}

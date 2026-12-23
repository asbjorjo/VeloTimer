using System.ComponentModel.DataAnnotations;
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

/// <summary>
/// The <c>atmosphericSensor</c> group of the <c>agent</c> section (bound from <c>Agent:AtmosphericSensor</c>), reported
/// by agents that register an <see cref="IAtmosphericSensor"/>.
/// </summary>
public sealed class AtmosphericSensorOptions
{
    public const string Section = "Agent:AtmosphericSensor";

    // Conditions ignores a sensor whose latest reading is 15 minutes old, so a longer interval would switch it on and off.
    internal static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(10), MaximumInterval = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How often registered sensors are read, 10 seconds to 10 minutes; followed live. Default one minute. A value outside
    /// the limits runs at the nearest one (<see cref="EffectiveInterval"/>) and has no <c>Range</c>: a refused local value
    /// would keep the agent from running any configuration.
    /// </summary>
    [Display(Name = "Sensor interval", Description = "How often the agent reads its temperature, humidity and pressure sensors: "
        + "10 seconds to 10 minutes, and the nearest of these for other values. An agent that sends only readings shows as Idle between them above 2 minutes.")]
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    internal TimeSpan EffectiveInterval() =>
        Interval < MinimumInterval ? MinimumInterval : Interval > MaximumInterval ? MaximumInterval : Interval;
}

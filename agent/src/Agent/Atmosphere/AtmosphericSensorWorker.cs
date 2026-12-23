using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VeloTime.Agent.Configuration;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Capabilities;
using VeloTime.Agent.Model;
using VeloTime.Agent.Service;

namespace VeloTime.Agent.Atmosphere;

/// <summary>
/// Reads every registered <see cref="IAtmosphericSensor"/> on <see cref="AtmosphericSensorOptions.Interval"/> once the
/// agent runs a valid configuration, and enqueues the readings through the agent outbox. A changed interval applies from
/// the next reading on, without a restart. Does nothing without sensors.
/// </summary>
internal sealed class AtmosphericSensorWorker(IEnumerable<IAtmosphericSensor> sensors, IServiceScopeFactory scopes,
    IAgentConfigurationGate gate, IOptionsMonitor<AtmosphericSensorOptions> options, TimeProvider time,
    ILogger<AtmosphericSensorWorker> logger) : BackgroundService
{
    private static readonly TimeSpan MinimumInterval = TimeSpan.Parse(AtmosphericSensorOptions.MinimumInterval, CultureInfo.InvariantCulture);
    private static readonly TimeSpan MaximumInterval = TimeSpan.Parse(AtmosphericSensorOptions.MaximumInterval, CultureInfo.InvariantCulture);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var all = sensors.ToList();
        if (all.Count == 0) return;
        await gate.WaitForConfigurationAsync(stoppingToken);
        using var timer = new PeriodicTimer(Interval(options.CurrentValue), time);
        // Every configuration reload raises OnChange; setting Period restarts the wait, so only a new interval does.
        void Follow(AtmosphericSensorOptions current)
        {
            var interval = Interval(current);
            if (interval != timer.Period) timer.Period = interval;
        }
        using var changes = options.OnChange(Follow);
        Follow(options.CurrentValue); // a change between the first read and OnChange
        do
        {
            var readings = new List<AtmosphericReading>();
            foreach (var sensor in all)
            {
                try
                {
                    if (await sensor.ReadAsync(stoppingToken) is { } reading) readings.Add(reading);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(exception, "Atmospheric sensor {Sensor} could not be read.", sensor.GetType().Name);
                }
            }
            if (readings.Count == 0) continue;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync(readings, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // A reading is worth little a minute later: drop it and send the next.
                logger.LogWarning(exception, "Atmospheric readings could not be enqueued.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Static mode runs on local settings nobody checked, so the limits are kept here too.</summary>
    private static TimeSpan Interval(AtmosphericSensorOptions options) =>
        options.Interval < MinimumInterval ? MinimumInterval : options.Interval > MaximumInterval ? MaximumInterval : options.Interval;
}

/// <summary>Advertises <see cref="AgentCapabilities.AtmosphericSensor"/> when at least one sensor is registered.</summary>
internal sealed class AtmosphericSensorCapabilityProvider(IEnumerable<IAtmosphericSensor> sensors) : IAgentCapabilityProvider
{
    public ValueTask<IReadOnlyList<AgentCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<AgentCapability>>(
            sensors.Any() ? [new AgentCapability(AgentCapabilities.AtmosphericSensor)] : []);

    public event EventHandler? CapabilityChanged { add { } remove { } }
}

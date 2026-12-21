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
/// agent runs a valid configuration, and enqueues the readings through the agent outbox. Does nothing without sensors.
/// </summary>
internal sealed class AtmosphericSensorWorker(IEnumerable<IAtmosphericSensor> sensors, IServiceScopeFactory scopes,
    IAgentConfigurationGate gate, IOptions<AtmosphericSensorOptions> options, ILogger<AtmosphericSensorWorker> logger) : BackgroundService
{
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var all = sensors.ToList();
        if (all.Count == 0) return;
        await gate.WaitForConfigurationAsync(stoppingToken);
        var interval = options.Value.Interval < MinimumInterval ? MinimumInterval : options.Value.Interval;
        using var timer = new PeriodicTimer(interval);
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
}

/// <summary>Advertises <see cref="AgentCapabilities.AtmosphericSensor"/> when at least one sensor is registered.</summary>
internal sealed class AtmosphericSensorCapabilityProvider(IEnumerable<IAtmosphericSensor> sensors) : IAgentCapabilityProvider
{
    public ValueTask<IReadOnlyList<AgentCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<AgentCapability>>(
            sensors.Any() ? [new AgentCapability(AgentCapabilities.AtmosphericSensor)] : []);

    public event EventHandler? CapabilityChanged { add { } remove { } }
}

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using VeloTime.Agent.Configuration;
using VeloTime.Agent.Model;
using VeloTime.Agent.Service;

namespace VeloTime.Agent.Dummy
{
    /// <summary>
    /// Simulates a small group of riders circulating over a fixed set of loops, sending each passing of
    /// <see cref="DummySchedule"/> as its time comes. Every passing carries a stable SourcePassingId from PassingId.Create.
    /// Everything goes through <see cref="MessagingService"/>, so passings land in the agent store and the dummy
    /// advertises and serves <c>AgentStore</c> replays; with <c>Dummy:ReplaySource:Enabled</c> it also serves
    /// <c>Source</c> replays from the same timetable. Passings carry a numeric strength and hit count (occasionally
    /// flagged low), and every loop sends a status sample every <see cref="StatusInterval"/> with random-walk noise, so
    /// the loop health pages have data to graph in development.
    /// </summary>
    internal class DummyWorker : IHostedService
    {
        private static readonly TimeSpan PassingPoll = TimeSpan.FromSeconds(1);
        private const double NominalNoise = 20;
        private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(5);
        // 35 °C in kelvin; the contract uses SI units.
        private const double NominalTemperature = 308.15;

        private readonly ILogger<DummyWorker> logger;
        private readonly IServiceScopeFactory scopes;
        private readonly IOptions<DummyOptions> options;
        private readonly IAgentConfigurationGate gate;
        private CancellationTokenSource? stopping;
        private Task? running;
        private Task? status;

        public DummyWorker(ILogger<DummyWorker> logger, IServiceScopeFactory scopes, IOptions<DummyOptions> options, IAgentConfigurationGate gate)
        {
            this.gate = gate;
            this.logger = logger;
            this.scopes = scopes;
            // The profile is resolved once the configuration passed validation (after the gate), so a bad remote
            // value is reported as Rejected instead of failing the host.
            this.options = options;
        }

        // MessagingService is scoped; use one scope per operation.
        private async Task SendAsync(Func<MessagingService, Task> send)
        {
            await using var scope = scopes.CreateAsyncScope();
            await send(scope.ServiceProvider.GetRequiredService<MessagingService>());
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            logger.LogInformation("Dummy Worker started; it runs once its configuration is in place");
            stopping = new CancellationTokenSource();
            running = RunAsync(stopping.Token);
            status = RunStatusAsync(stopping.Token);
            return Task.CompletedTask;
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            try
            {
                await gate.WaitForConfigurationAsync(cancellationToken);
                var profile = DummyProfile.For(options.Value.Profile);
                logger.LogInformation("Dummy Worker sends passings with the {Profile} profile", profile.Name);
                // Passings while the dummy was down are not sent; a Source replay recovers them.
                var sentUntil = DateTime.UtcNow;
                using var timer = new PeriodicTimer(PassingPoll);
                while (await timer.WaitForNextTickAsync(cancellationToken))
                {
                    var now = DateTime.UtcNow;
                    var due = DummySchedule.Between(sentUntil, now, profile).ToList();
                    try
                    {
                        if (due.Count > 0) await SendAsync(service => service.SendEventsAsync(due, cancellationToken));
                        sentUntil = now;
                    }
                    catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        // Not advancing means the same passings are tried again on the next tick.
                        logger.LogWarning(exception, "Could not store {Count} passings; retrying.", due.Count);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        private async Task RunStatusAsync(CancellationToken cancellationToken)
        {
            try
            {
                await gate.WaitForConfigurationAsync(cancellationToken);
                var profile = DummyProfile.For(options.Value.Profile);
                var random = new Random();
                var noise = profile.Loops.ToDictionary(l => l, _ => NominalNoise);
                var temperature = NominalTemperature;
                using var timer = new PeriodicTimer(StatusInterval);
                do
                {
                    var time = DateTime.UtcNow;
                    temperature = Math.Clamp(temperature + (random.NextDouble() - 0.5) * 0.2, NominalTemperature - 10, NominalTemperature + 15);
                    foreach (var loop in profile.Loops)
                    {
                        // Random walk pulled back towards the nominal level, with rare spikes of interference.
                        var next = noise[loop] + (random.NextDouble() - 0.5) * 4 + (NominalNoise - noise[loop]) * 0.05;
                        if (random.NextDouble() < 0.01) next += 30;
                        noise[loop] = Math.Clamp(next, 0, 100);
                        var sample = new LoopStatus
                        {
                            Time = time,
                            LoopId = loop,
                            Noise = Math.Round(noise[loop], 1),
                            LoopTriggers = random.Next(0, 3),
                            DecoderTemperature = Math.Round(temperature, 2),
                            InputVoltage = Math.Round(12 + (random.NextDouble() - 0.5) * 0.4, 2),
                            TimeSynchronised = random.NextDouble() > 0.005,
                            SatellitesInUse = random.Next(6, 12),
                            DecoderId = "dummy-decoder",
                            NoiseSharesStrengthScale = true
                        };
                        await SendAsync(service => service.SendEventAsync(sample, cancellationToken));
                    }
                } while (await timer.WaitForNextTickAsync(cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            stopping?.Cancel();
            if (running is not null) await running.WaitAsync(cancellationToken);
            if (status is not null) await status.WaitAsync(cancellationToken);
            logger.LogInformation("Dummy Worker stopped");
        }
    }
}

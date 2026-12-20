using SlimMessageBus;
using System.Diagnostics;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Handlers;

/// <summary>
/// Forwards an agent's atmospheric sensor reading to Conditions with the installation's facility at the reading's
/// time (docs/atmospheric-conditions-plan.md, phase 4). Invalid readings and readings from an installation without a
/// facility are dropped, not retried.
/// </summary>
public class AtmosphericReadingHandler(AtmosphericReadingService readings) : IConsumer<AtmosphericReadingV1>, IConsumerWithContext
{
    public required IConsumerContext Context { get; set; }

    public async Task OnHandle(AtmosphericReadingV1 message, CancellationToken cancellationToken)
    {
        using var activity = Instrumentation.Source.StartActivity("Handle AtmosphericReadingV1");
        Context.Headers.TryGetValue("AgentId", out var agentIdObj);
        var agentId = agentIdObj?.ToString();
        if (string.IsNullOrWhiteSpace(agentId))
        {
            activity?.SetStatus(ActivityStatusCode.Error, "AgentId is missing in message properties");
            throw new InvalidOperationException("AgentId is missing in message properties");
        }
        activity?.SetTag("AgentId", agentId);
        activity?.SetTag("SensorId", message.SensorId);
        var outcome = await readings.ForwardAsync(new AtmosphericObservation(agentId, message.SensorId, message.Placement, message.Time,
            message.Temperature, message.RelativeHumidity, message.Pressure), cancellationToken);
        activity?.SetTag("Outcome", outcome.ToString());
        activity?.SetStatus(ActivityStatusCode.Ok);
    }
}

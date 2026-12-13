using Microsoft.Extensions.Logging;
using SlimMessageBus;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Interceptor;
using VeloTime.Agent.Interface;
using VeloTime.Module.Timing;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Messaging;

/// <summary>
/// Lets only messages from registered, non-revoked agents through (docs/agent-onboarding-plan.md). Runs before every
/// agent message handler; a message without an <c>AgentId</c> is left to the handler, which rejects it as before.
/// </summary>
public sealed class AgentGateInterceptor<TMessage>(InstallationService installations) : IConsumerInterceptor<TMessage>
{
    public async Task<object> OnHandle(TMessage message, Func<Task<object>> next, IConsumerContext context)
    {
        if (context.Headers.TryGetValue(AgentControl.AgentIdHeader, out var value) && value?.ToString() is { Length: > 0 } agentId)
            await installations.GetAllowedInstallationForAgent(agentId, context.CancellationToken);
        return await next();
    }
}

/// <summary>
/// Dead-letters messages from unknown or revoked agents at once, with the rejection as the dead-letter reason, instead
/// of retrying them. Every other failure keeps the default handling (abandon and retry).
/// </summary>
public sealed class AgentGateErrorHandler<TMessage>(Metrics metrics, ILogger<AgentGateErrorHandler<TMessage>> logger)
    : ServiceBusConsumerErrorHandler<TMessage>
{
    public override Task<ProcessResult> OnHandleError(TMessage message, IConsumerContext consumerContext, Exception exception, int attempts)
    {
        if (exception is not AgentNotAllowedException rejected) return Task.FromResult(Failure());
        metrics.AgentMessageRejected(rejected.Reason);
        logger.LogWarning("Dead-lettered {MessageType} from agent {AgentId}: {Reason}.", typeof(TMessage).Name, rejected.AgentId, rejected.Reason);
        return Task.FromResult(DeadLetter(rejected.Reason.ToString(), rejected.Message));
    }
}

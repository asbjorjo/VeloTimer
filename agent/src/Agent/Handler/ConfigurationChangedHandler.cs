using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SlimMessageBus;
using VeloTime.Agent.Capabilities;
using VeloTime.Agent.Configuration;
using VeloTime.Agent.Interface.Messages.Control;

namespace VeloTime.Agent.Handler;

/// <summary>An administrator saved a new configuration: fetch it now instead of at the next poll.</summary>
public class ConfigurationChangedHandler(IServiceProvider services, IOptions<AgentOptions> options,
    ILogger<ConfigurationChangedHandler> logger) : IConsumer<ConfigurationChangedV1>
{
    public Task OnHandle(ConfigurationChangedV1 message, CancellationToken cancellationToken)
    {
        if (!ControlCommandGuard.IsForThisAgent(message.AgentId, options.Value, logger, nameof(ConfigurationChangedV1)))
            return Task.CompletedTask;
        var worker = services.GetService<AgentConfigurationWorker>();
        if (worker is null)
        {
            logger.LogInformation("Configuration version {Version} saved, but this agent runs in static mode and takes no remote configuration.", message.Version);
            return Task.CompletedTask;
        }
        logger.LogInformation("Configuration version {Version} saved ({RequestId}); fetching it.", message.Version, message.RequestId);
        worker.RequestFetch();
        return Task.CompletedTask;
    }
}

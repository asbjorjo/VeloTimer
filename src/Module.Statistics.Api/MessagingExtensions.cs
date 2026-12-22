using OpenTelemetry.Trace;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Serialization.SystemTextJson;
using VeloTime.Module.Common.Azure;
using VeloTime.Module.Statistics.Interface.Messages;
using VeloTime.Module.Statistics.Messaging;

namespace VeloTime.Module.Statistics.Api;

public static class MessagingExtensions
{
    /// <summary>
    /// <c>RidingSessionChangedV1</c> for device recording uploads and deletes (api/device-recording-contract.md "Change
    /// events"), enqueued in the request's transaction into <c>statistics.smb_outbox</c>, the table the processors send
    /// from. Produce only: the API consumes nothing. Without a message bus the events are skipped (a warning at startup)
    /// and uploads and deletes still succeed; Export then misses these device data changes.
    /// </summary>
    public static IHostApplicationBuilder AddStatisticsEventMessaging(this IHostApplicationBuilder builder)
    {
        // The Azure identity when configured (docs/azure-workload-identity-plan.md), otherwise the SAS connection string.
        var connection = MessageBusConnection.From(builder.Configuration);
        if (!connection.IsConfigured)
        {
            builder.Services.AddSingleton<IStatisticsEventPublisher, DisabledStatisticsEventPublisher>();
            builder.Services.AddHostedService<StatisticsEventsDisabledWarning>();
            return builder;
        }

        builder.Services.ConfigureOpenTelemetryTracerProvider(tracer => tracer.AddSource("Azure.Messaging.*"));
        builder.Services.AddSlimMessageBus(mbb =>
        {
            mbb.AutoStartConsumersEnabled(false);
            mbb.WithProviderServiceBus(options =>
            {
                options.UseConnection(connection);
                // The Statistics topic is provisioned by the VeloTime.MessageBus.Topology deployment job,
                // so broker outages do not block API startup.
                options.TopologyProvisioning.Enabled = false;
            });
            mbb.AddJsonSerializer();
            mbb.WithHeaderModifier((headers, message) => headers["MessageName"] = message.GetType().Name);
            mbb.AddStatisticsEventsWithOutbox();
        });
        builder.Services.AddStatisticsEventPublisher();
        builder.Services.AddHostedService<StatisticsEventsOutboxStartup>();
        return builder;
    }
}

/// <summary>Without a message bus: riding session change events are dropped, each drop logged at Debug.</summary>
internal sealed class DisabledStatisticsEventPublisher(ILogger<DisabledStatisticsEventPublisher> logger) : IStatisticsEventPublisher
{
    public Task EnqueueAsync(IReadOnlyList<RidingSessionChangedV1> events, CancellationToken cancellationToken)
    {
        if (events.Count > 0)
            logger.LogDebug("No message bus configured: skipped {Count} riding session change event(s)", events.Count);
        return Task.CompletedTask;
    }
}

internal sealed class StatisticsEventsDisabledWarning(ILogger<StatisticsEventsDisabledWarning> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogWarning("No message bus configured (ConnectionStrings:MessageBus, or AzureIdentity with {Namespace}): " +
            "device recording changes are not announced (RidingSessionChangedV1), so auto-export misses them", MessageBusConnection.NamespaceKey);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class StatisticsEventsOutboxStartup(IMasterMessageBus bus) : IHostedService
{
    // Unlike AutoStart, Start propagates outbox migration failures instead of logging and continuing startup.
    public Task StartAsync(CancellationToken cancellationToken) => bus.Start();
    public Task StopAsync(CancellationToken cancellationToken) => bus.Stop();
}

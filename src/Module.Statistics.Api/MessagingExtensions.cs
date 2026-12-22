using OpenTelemetry.Trace;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Serialization.SystemTextJson;
using VeloTime.Module.Common.Azure;
using VeloTime.Module.Statistics.Messaging;

namespace VeloTime.Module.Statistics.Api;

public static class MessagingExtensions
{
    /// <summary>
    /// <c>RidingSessionChangedV1</c> for device recording uploads and deletes (api/device-recording-contract.md "Change
    /// events"), enqueued in the request's transaction into <c>statistics.smb_outbox</c>, the table the processors send
    /// from. Produce only: the API consumes nothing.
    /// </summary>
    public static IHostApplicationBuilder AddStatisticsEventMessaging(this IHostApplicationBuilder builder)
    {
        // The Azure identity when configured (docs/azure-workload-identity-plan.md), otherwise the SAS connection string.
        var connection = MessageBusConnection.From(builder.Configuration);
        if (!connection.IsConfigured)
            throw new InvalidOperationException("ConnectionStrings:MessageBus is required for riding session change events (or AzureIdentity with MessageBus:FullyQualifiedNamespace).");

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

internal sealed class StatisticsEventsOutboxStartup(IMasterMessageBus bus) : IHostedService
{
    // Unlike AutoStart, Start propagates outbox migration failures instead of logging and continuing startup.
    public Task StartAsync(CancellationToken cancellationToken) => bus.Start();
    public Task StopAsync(CancellationToken cancellationToken) => bus.Stop();
}

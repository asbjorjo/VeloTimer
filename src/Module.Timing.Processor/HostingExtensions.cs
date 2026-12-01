using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Trace;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Serialization.SystemTextJson;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Module.Timing;
using VeloTime.Module.Timing.Handlers;
using VeloTime.Module.Timing.Messaging;
using VeloTime.Module.Timing.Operations;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Timing.Storage;
using VeloTime.Module.Common.Operations;

public static class StartupExtensions
{
    public static IHostApplicationBuilder AddServices(this IHostApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;

        var env = builder.Environment;

        services.ConfigureOpenTelemetryTracerProvider(tracer =>
        {
            tracer.AddSource("Azure.Messaging.*");
        });

        var sessions = SessionConsumerSettings.From(configuration);
        services.AddSlimMessageBus(mbb =>
        {
            mbb.WithProviderServiceBus(options =>
            {
                options.ConnectionString = configuration.GetConnectionString("MessageBus");
                // One session per transponder: enough slots for a busy track, released quickly between passings.
                options.MaxConcurrentSessions = sessions.MaxConcurrentSessions;
                options.SessionIdleTimeout = sessions.SessionIdleTimeout;
                // Topics, subscriptions and filter rules are owned by the VeloTime.MessageBus.Topology
                // deployment job so its declared rules stay authoritative.
                options.TopologyProvisioning.Enabled = false;
            });
            mbb.AddJsonSerializer();
            mbb.WithHeaderModifier((headers, message) =>
            {
                headers["MessageName"] = message.GetType().Name;
            });
            mbb.Consume<PassingObservedV1>(x => x
                .Topic("velotime-agent")
                .SubscriptionName("timing")
                .SubscriptionSqlFilter($"MessageName = '{nameof(PassingObservedV1)}'")
                .WithConsumer<PassingObservedHandler>()
                .Instances(1)
                .EnableSession(s =>
                {
                    //s.MaxConcurrentSessions(1);
                }));
            // PassingRecordedV1 is enqueued in the passing's transaction and dispatched from timing.smb_outbox.
            mbb.AddTimingEventsWithOutbox(configuration.GetValue(TimingOutboxExtensions.PollBatchSizeKey, TimingOutboxExtensions.DefaultPollBatchSize));
            mbb.Consume<InstallationLayoutEvent>(x => x
                .Topic("velotime-agent")
                .SubscriptionName("infrastructure")
                .SubscriptionSqlFilter($"MessageName = '{nameof(InstallationLayoutEvent)}'")
                .WithConsumer<InstallationLayoutHandler>()
                .Instances(1));
            mbb.Consume<LoopStatusV1>(x => x
                .Topic("velotime-agent")
                .SubscriptionName("infrastructure")
                .SubscriptionSqlFilter($"MessageName = '{nameof(LoopStatusV1)}'")
                .WithConsumer<LoopStatusHandler>());
            mbb.Consume<AgentCapabilitiesV1>(x => x
                .Topic("velotime-agent")
                .SubscriptionName("infrastructure")
                .SubscriptionSqlFilter($"MessageName = '{nameof(AgentCapabilitiesV1)}'")
                .WithConsumer<AgentCapabilitiesHandler>());
            mbb.Consume<PassingReplayStatusV1>(x => x
                .Topic("velotime-agent")
                .SubscriptionName("infrastructure")
                .SubscriptionSqlFilter($"MessageName = '{nameof(PassingReplayStatusV1)}'")
                .WithConsumer<PassingReplayStatusHandler>());
            mbb.AddServicesFromAssemblyContaining<PassingObservedHandler>();
        });

        services.AddScoped<IAgentService, AgentService>();
        services.AddHostedService<PassingReplayExpiryWorker>();

        builder.AddModuleTiming();
        // Loop health gauges (docs/loop-health-plan.md Phase 3).
        services.AddOptions<LoopHealthMonitorOptions>()
            .Bind(configuration.GetSection(LoopHealthMonitorOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddHostedService<LoopHealthMonitor>();
        // Delivery health (plan Phase 5): the shared Timing outbox and this host's dead-letter queues.
        builder.AddOutboxMonitor<TimingDbContext>("timing", "timing");
        builder.AddDeadLetterMonitor(
            new DeadLetterSubscription("velotime-agent", "timing"),
            new DeadLetterSubscription("velotime-agent", "infrastructure"));

        return builder;
    }
}

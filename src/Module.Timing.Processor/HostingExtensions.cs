using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Trace;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Serialization.SystemTextJson;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Module.Timing;
using VeloTime.Module.Timing.Handlers;
using VeloTime.Module.Timing.Messaging;
using VeloTime.Module.Timing.Operations;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Timing.Storage;
using VeloTime.Module.Common.Azure;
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
        // Live (default) consumes live passings and every other agent event; Replay consumes only replayed passings
        // (production cluster plan, Part 3). Both lanes run the same image.
        var lane = ProcessorLaneSettings.From(configuration, "Timing:Processor");
        // The Azure identity when configured (docs/azure-workload-identity-plan.md), otherwise the SAS connection string.
        var bus = MessageBusConnection.From(configuration);
        services.AddSlimMessageBus(mbb =>
        {
            mbb.WithProviderServiceBus(options =>
            {
                options.UseConnection(bus);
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
            // PassingRecordedV1 is enqueued in the passing's transaction and dispatched from timing.smb_outbox.
            mbb.AddTimingEventsWithOutbox(configuration.GetValue(TimingOutboxExtensions.PollBatchSizeKey, TimingOutboxExtensions.DefaultPollBatchSize));
            if (lane.IsReplay)
            {
                // Replayed passings in any order: competing consumers without sessions, paced by the outbox backlog.
                mbb.Consume<PassingObservedV1>(x => x
                    .Topic("velotime-agent")
                    .SubscriptionName(TimingSubscriptions.Replay)
                    .SubscriptionSqlFilter($"MessageName = '{nameof(PassingObservedV1)}' AND {AgentControl.ReplayRequestIdHeader} IS NOT NULL")
                    .WithConsumer<ReplayPassingObservedHandler>()
                    .Instances(lane.ReplayConsumers)
                    .PrefetchCount(lane.ReplayPrefetch)
                    // A message held by back-pressure keeps its lock instead of being redelivered towards dead-lettering.
                    .MaxAutoLockRenewalDuration(ProcessorLaneSettings.ReplayLockRenewal));
            }
            else
            {
                mbb.Consume<PassingObservedV1>(x => x
                    .Topic("velotime-agent")
                    .SubscriptionName(TimingSubscriptions.Live)
                    .SubscriptionSqlFilter($"MessageName = '{nameof(PassingObservedV1)}' AND {AgentControl.ReplayRequestIdHeader} IS NULL")
                    .WithConsumer<PassingObservedHandler>()
                    .Instances(1)
                    .EnableSession());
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
                mbb.Consume<AtmosphericReadingV1>(x => x
                    .Topic("velotime-agent")
                    .SubscriptionName("infrastructure")
                    .SubscriptionSqlFilter($"MessageName = '{nameof(AtmosphericReadingV1)}'")
                    .WithConsumer<AtmosphericReadingHandler>());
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
            }
            mbb.AddServicesFromAssemblyContaining<PassingObservedHandler>();
        });

        services.AddScoped<IAgentService, AgentService>();
        // Only registered, non-revoked agents get through; others are dead-lettered (docs/agent-onboarding-plan.md).
        services.AddAgentGate<PassingObservedV1>();
        services.AddAgentGate<InstallationLayoutEvent>();
        services.AddAgentGate<LoopStatusV1>();
        services.AddAgentGate<AtmosphericReadingV1>();
        services.AddAgentGate<AgentCapabilitiesV1>();
        services.AddAgentGate<PassingReplayStatusV1>();
        builder.AddModuleTiming();

        if (lane.IsReplay)
        {
            services.AddSingleton<ITimingOutboxBacklog, TimingOutboxBacklog>();
            services.AddSingleton<TimingReplayBackPressure>();
            builder.AddDeadLetterMonitor(new DeadLetterSubscription("velotime-agent", TimingSubscriptions.Replay));
            return builder;
        }

        services.AddHostedService<PassingReplayExpiryWorker>();
        // Per-agent control subscriptions follow the agents' registration (docs/agent-onboarding-plan.md, section 4).
        builder.AddAgentSubscriptionReconciler();
        // Loop health gauges (docs/loop-health-plan.md Phase 3).
        services.AddOptions<LoopHealthMonitorOptions>()
            .Bind(configuration.GetSection(LoopHealthMonitorOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddHostedService<LoopHealthMonitor>();
        // Delivery health (plan Phase 5): the shared Timing outbox and this host's dead-letter queues.
        builder.AddOutboxMonitor<TimingDbContext>("timing", "timing");
        builder.AddDeadLetterMonitor(
            new DeadLetterSubscription("velotime-agent", TimingSubscriptions.Live),
            new DeadLetterSubscription("velotime-agent", "infrastructure"));

        return builder;
    }
}

internal static class AgentGateRegistration
{
    public static IServiceCollection AddAgentGate<TMessage>(this IServiceCollection services)
    {
        services.AddScoped<SlimMessageBus.Host.Interceptor.IConsumerInterceptor<TMessage>, AgentGateInterceptor<TMessage>>();
        services.AddScoped<IServiceBusConsumerErrorHandler<TMessage>, AgentGateErrorHandler<TMessage>>();
        return services;
    }
}

/// <summary>The Timing processor's passing subscriptions on <c>velotime-agent</c>.</summary>
public static class TimingSubscriptions
{
    public const string Live = "timing";
    public const string Replay = "timing-replay";
}

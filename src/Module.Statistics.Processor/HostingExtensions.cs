using Duende.AccessTokenManagement;
using OpenTelemetry.Trace;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Serialization.SystemTextJson;
using VeloTime.Module.Common.Azure;
using VeloTime.Module.Common.Operations;
using VeloTime.Module.Facilities.Interface.Messages;
using VeloTime.Module.Statistics;
using VeloTime.Module.Statistics.Handlers;
using VeloTime.Module.Statistics.Messaging;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Timing.Interface.Messages;

internal static class StartupExtensions
{
    internal static IHostApplicationBuilder AddServices(this IHostApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;

        var env = builder.Environment;

        services.ConfigureOpenTelemetryTracerProvider(tracer =>
        {
            tracer.AddSource("Azure.Messaging.*");
        });

        var sessions = SessionConsumerSettings.From(configuration);
        // Live (default) or Replay: the replay lane consumes only replayed passing facts; both run a recompute worker.
        var lane = ProcessorLaneSettings.From(configuration, "Statistics:Processor");
        // SAS connection string, or the pod's federated identity when AzureIdentity is set (docs/azure-workload-identity-plan.md).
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
            if (lane.IsReplay)
            {
                // Replayed passing facts in any order: competing consumers without sessions (production cluster plan, Part 3).
                mbb.Consume<PassingRecordedV1>(x => x
                    .Topic("velotime-timing")
                    .SubscriptionName(StatisticsSubscriptions.Replay)
                    .SubscriptionSqlFilter($"MessageName = '{nameof(PassingRecordedV1)}' AND {PassingRecordedV1.ReplayHeader} IS NOT NULL")
                    .WithConsumer<PassingRecordedHandler>()
                    .Instances(lane.ReplayConsumers)
                    .PrefetchCount(lane.ReplayPrefetch)
                    // A message held by back-pressure keeps its lock instead of being redelivered towards dead-lettering.
                    .MaxAutoLockRenewalDuration(ProcessorLaneSettings.ReplayLockRenewal));
            }
            else
            {
                // Passing facts, ownership changes and installation facility changes share the session-enabled "statistics" subscription on the
                // Timing topic; passings and ownership are keyed by transponder, facility changes by installation. Statistics no longer messages itself (plan §3.3).
                mbb.Consume<PassingRecordedV1>(x => x
                    .Topic("velotime-timing")
                    .SubscriptionName(StatisticsSubscriptions.Live)
                    .SubscriptionSqlFilter($"MessageName = '{nameof(PassingRecordedV1)}' AND {PassingRecordedV1.ReplayHeader} IS NULL")
                    .WithConsumer<PassingRecordedHandler>()
                    .Instances(1)
                    .EnableSession());
                mbb.Consume<TransponderOwnershipChanged>(x => x
                    .Topic("velotime-timing")
                    .SubscriptionName("statistics")
                    .SubscriptionSqlFilter($"MessageName = '{nameof(TransponderOwnershipChanged)}'")
                    .WithConsumer<TransponderOwnershipChangedHandler>()
                    .Instances(1)
                    .EnableSession());
                // Facilities course configuration changes, one session per facility so a facility's edits stay in order.
                mbb.Consume<CourseConfigChangedV1>(x => x
                    .Topic("velotime-facilities")
                    .SubscriptionName("statistics")
                    .SubscriptionSqlFilter($"MessageName = '{nameof(CourseConfigChangedV1)}'")
                    .WithConsumer<CourseConfigChangedHandler>()
                    .Instances(1)
                    .EnableSession());
                mbb.Consume<FacilitySportChangedV1>(x => x
                    .Topic("velotime-facilities")
                    .SubscriptionName("statistics")
                    .SubscriptionSqlFilter($"MessageName = '{nameof(FacilitySportChangedV1)}'")
                    .WithConsumer<FacilitySportChangedHandler>()
                    .Instances(1)
                    .EnableSession());
                mbb.Consume<InstallationFacilityChangedV1>(x => x
                    .Topic("velotime-timing")
                    .SubscriptionName("statistics")
                    .SubscriptionSqlFilter($"MessageName = '{nameof(InstallationFacilityChangedV1)}'")
                    .WithConsumer<InstallationFacilityChangedHandler>()
                    .Instances(1)
                    .EnableSession());
            }
            // RidingSessionChangedV1 (docs/session-export-plan.md, phase 3) is enqueued in the recompute transaction and
            // sent from statistics.smb_outbox; both lanes recompute, so both write to and send from it.
            mbb.AddStatisticsEventsWithOutbox();
            mbb.AddServicesFromAssemblyContaining<TransponderOwnershipChangedHandler>();
        });
        services.AddStatisticsEventPublisher();

        builder.AddModuleIdentity("velotime.statistics.processor");

        services.AddTimingClient()
            .AddDefaultAccessTokenResiliency()
            .AddClientCredentialsTokenHandler(ClientCredentialsClientName.Parse("velotime.statistics.processor"));
        services.AddScoped<ITransponderOwnershipReader, TransponderOwnershipReader>();
        services.AddScoped<StatisticsOwnershipService>();
        services.AddOptions<StatisticsRecomputeOptions>()
            .Bind(configuration.GetSection(StatisticsRecomputeOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        // The replay lane is the background lane: configuration, admin, migration and replay recomputes. The live
        // processor claims everything unless told to leave background work to that lane (production cluster plan, Part 3).
        services.PostConfigure<StatisticsRecomputeOptions>(o =>
            o.Claims ??= lane.IsReplay ? RecomputeClaimScope.Background : RecomputeClaimScope.All);
        services.AddSingleton<StatisticsRecomputeSignal>();
        services.AddScoped<IStatisticsConfigurationSource, HttpStatisticsConfigurationSource>();
        services.AddScoped<StatisticsConfigurationHistory>();
        services.AddScoped<StatisticsRecomputeService>();
        // Transponder battery warnings (docs/transponder-battery-warning.md): detected in the recompute transaction,
        // delivered to Notifications by the live lane only.
        services.AddOptions<BatteryWarningOptions>()
            .Bind(configuration.GetSection(BatteryWarningOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<BatteryWarningDetector>();
        if (!lane.IsReplay)
        {
            services.AddNotificationsClient()
                .AddDefaultAccessTokenResiliency()
                .AddClientCredentialsTokenHandler(ClientCredentialsClientName.Parse("velotime.statistics.processor"));
            services.AddScoped<IBatteryWarningSender, NotificationsBatteryWarningSender>();
            services.AddScoped<BatteryWarningDeliveryService>();
            services.AddHostedService<BatteryWarningDeliveryWorker>();
        }
        services.AddHostedService<StatisticsRecomputeWorker>();
        if (!lane.IsReplay)
        {
            // One host samples the shared backlog; the replay lane would only duplicate the gauges.
            services.AddOptions<StatisticsBacklogMonitorOptions>()
                .Bind(configuration.GetSection(StatisticsBacklogMonitorOptions.Section))
                .ValidateDataAnnotations()
                .ValidateOnStart();
            services.AddHostedService<StatisticsBacklogMonitor>();
            builder.AddOutboxMonitor<StatisticsDbContext>("statistics", "statistics");
            // Hourly facility conditions for the session page and rider analysis (docs/atmospheric-conditions-plan.md,
            // phase 3), read from the Conditions API's anonymous internal hours route. One lane copies; the replay lane
            // would only repeat it.
            services.AddOptions<ConditionsSyncOptions>()
                .Bind(configuration.GetSection(ConditionsSyncOptions.Section))
                .ValidateDataAnnotations()
                .ValidateOnStart();
            if (services.All(descriptor => descriptor.ServiceType != typeof(TimeProvider))) services.AddSingleton(TimeProvider.System);
            services.AddConditionsClient();
            services.AddScoped<FacilityConditionsCopy>();
            services.AddHostedService<ConditionsSyncWorker>();
            services.AddHostedService<SessionPowerSweepWorker>();
        }

        services.AddFacilitiesClient()
            .AddDefaultAccessTokenResiliency()
            .AddClientCredentialsTokenHandler(ClientCredentialsClientName.Parse("velotime.statistics.processor"));

        builder.AddModuleStatistics();
        if (lane.IsReplay)
            builder.AddDeadLetterMonitor(new DeadLetterSubscription("velotime-timing", StatisticsSubscriptions.Replay));
        else
            builder.AddDeadLetterMonitor(
                new DeadLetterSubscription("velotime-timing", StatisticsSubscriptions.Live),
                new DeadLetterSubscription("velotime-facilities", "statistics"));

        return builder;
    }
}

/// <summary>The Statistics processor's passing subscriptions on <c>velotime-timing</c>.</summary>
internal static class StatisticsSubscriptions
{
    public const string Live = "statistics";
    public const string Replay = "statistics-replay";
}

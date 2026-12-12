using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using SlimMessageBus;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Outbox;
using SlimMessageBus.Host.Outbox.PostgreSql;
using SlimMessageBus.Host.Outbox.PostgreSql.DbContext;
using SlimMessageBus.Host.Serialization.SystemTextJson;
using VeloTime.Agent.Capabilities;
using VeloTime.Agent.Enrollment;
using VeloTime.Agent.Handler;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Control;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Logging;
using VeloTime.Agent.Messaging;
using VeloTime.Agent.Replay;
using VeloTime.Agent.Service;
using VeloTime.Agent.Storage;

namespace VeloTime.Agent;

public static class StartupExtensions
{
    internal const string ServiceVersionAttribute = "service.version";

    private static bool ResourceAttributesSetServiceVersion(IConfiguration configuration) =>
        (configuration["OTEL_RESOURCE_ATTRIBUTES"] ?? string.Empty)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(pair => pair.StartsWith(ServiceVersionAttribute + "=", StringComparison.Ordinal));

    private static IHostEnvironment? _env;

    /// <summary>
    /// Registers the shared agent infrastructure. <paramref name="agentType"/> is the constant the agent passes to
    /// <see cref="Identity.PassingId"/> (e.g. <c>P3</c>, <c>X2</c>); it is reported in <c>AgentCapabilitiesV1</c>.
    /// When omitted, <c>Agent:AgentType</c> from configuration is used, else <c>Unknown</c>.
    /// </summary>
    public static IHostApplicationBuilder ConfigureAgent(this IHostApplicationBuilder builder, string? agentType = null) =>
        builder.ConfigureAgent(agentType, enroll: null);

    /// <param name="enroll">Replaces start-up enrollment in tests.</param>
    internal static IHostApplicationBuilder ConfigureAgent(this IHostApplicationBuilder builder, string? agentType,
        Func<IConfiguration, AgentOptions, AgentIdentity>? enroll)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        configuration.AddEnvironmentVariables("VELOTIME_");

        _env = builder.Environment;

        builder.AddServiceDefaults();
        services.AddAgentLogDefaults();

        services.ConfigureOpenTelemetryTracerProvider(tracer =>
        {
            tracer.AddSource("Azure.Messaging.*");
            tracer.AddSource("VeloTime.Agent");
        });
        services.ConfigureOpenTelemetryMeterProvider(metrics =>
        {
            metrics.AddMeter("VeloTime.Agent");
        });

        var agentSettings = configuration.GetSection(AgentOptions.Section).Get<AgentOptions>() ?? new AgentOptions();
        // Services get service.version from the OpenTelemetry Operator (image tag); agents run outside the cluster, so
        // they send their own: Agent:AgentVersion, else the entry assembly's version. OTEL_RESOURCE_ATTRIBUTES still wins.
        if (!ResourceAttributesSetServiceVersion(configuration))
        {
            var serviceVersion = string.IsNullOrWhiteSpace(agentSettings.AgentVersion) ? AgentVersion.Default() : agentSettings.AgentVersion;
            services.AddOpenTelemetry().ConfigureResource(resource =>
                resource.AddAttributes([new KeyValuePair<string, object>(ServiceVersionAttribute, serviceVersion)]));
        }

        var configuredAgentId = configuration.GetValue("VELOTIME_AGENT", string.Empty) ?? string.Empty;
        AgentIdentity? identity = null;
        string agentId;
        if (!string.IsNullOrWhiteSpace(agentSettings.ApiUrl))
        {
            // Enrolled mode (docs/agent-onboarding-plan.md, section 5): the agent ID and Service Bus entities come from
            // enrollment, and the bus connects with short-lived tokens instead of a connection string.
            identity = (enroll ?? EnrollAtStartup)(configuration, agentSettings);
            agentId = identity.AgentId;
            if (configuredAgentId.Length > 0 && configuredAgentId != agentId)
                throw new InvalidOperationException(
                    $"VELOTIME_AGENT is {configuredAgentId}, but the enrollment code belongs to agent {agentId}. Use the code issued for {configuredAgentId}, or remove VELOTIME_AGENT.");
        }
        else
        {
            agentId = configuredAgentId;
            if (agentId == string.Empty)
            {
                throw new ArgumentException(
                    "Set Agent:ApiUrl and Agent:EnrollmentCode to enroll the agent, or VELOTIME_AGENT and ConnectionStrings:MessageBus for static mode.");
            }
        }

        services.AddOptions<AgentOptions>()
            .Bind(configuration.GetSection(AgentOptions.Section))
            .Configure(options =>
            {
                options.AgentId = agentId;
                if (!string.IsNullOrWhiteSpace(agentType)) options.AgentType = agentType;
            });

        var mbconfig = configuration.GetSection(MessageBusOptions.Section);
        var settings = mbconfig.Get<MessageBusOptions>() ?? new MessageBusOptions();
        if (settings.OutboxPollIdleSleep <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(settings.OutboxPollIdleSleep));
        if (settings.OutboxPollBatchSize is < 1 or > MessageBusOptions.MaxOutboxPollBatchSize)
            throw new ArgumentOutOfRangeException(nameof(settings.OutboxPollBatchSize),
                $"MessageBus:OutboxPollBatchSize must be between 1 and {MessageBusOptions.MaxOutboxPollBatchSize}.");
        if (settings.OutboxSampleInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(settings.OutboxSampleInterval));
        settings.ConnectionString = configuration.GetConnectionString(MessageBusOptions.ConnectionStringProperty) ?? string.Empty;

        services.TryAddSingleton(TimeProvider.System);
        if (identity is not null)
        {
            services.AddSingleton(identity);
            services.AddSingleton(_ => new AgentEnrollmentClient(CreateApiClient(agentSettings.ApiUrl!)));
            services.AddSingleton<AgentTokenProvider>();
            // Before the message bus's hosted service, so the first token is usually in place when the bus connects.
            services.AddHostedService(provider => provider.GetRequiredService<AgentTokenProvider>());
            services.AddSingleton(new OutboxBusRoute(SendBus));
        }
        else
        {
            services.AddSingleton(new OutboxBusRoute(null));
        }

        services.AddSlimMessageBus(mbb =>
        {
            // Set on the root before the child buses are added, so they inherit it.
            mbb.WithHeaderModifier((headers, message) =>
            {
                headers[AgentControl.AgentIdHeader] = agentId;
                headers["MessageName"] = message.GetType().Name;
            });
            if (identity is null)
            {
                // Static mode, for local development and tests: one bus on the namespace connection string. Like an
                // enrolled agent it provisions nothing; the Timing processor's reconciler owns the control subscription.
                mbb.WithProviderServiceBus(config =>
                {
                    config.ConnectionString = settings.ConnectionString;
                    config.TopologyProvisioning.Enabled = false;
                    config.ClientFactory = (_, provider) => new ServiceBusClient(provider.ConnectionString, ClientOptions());
                });
                DeclareProducers(mbb, settings.TopicName, agentId);
                DeclareControlConsumers(mbb, settings.ControlTopicName, agentId);
            }
            else
            {
                // A SAS token covers one entity, so publishing and the control consumer each get a bus with their own
                // client and token. Neither provisions anything: the tokens have no Manage rights.
                mbb.AddChildBus(SendBus, send =>
                {
                    send.WithProviderServiceBus(config => UseTokens(config, identity, provider => provider.SendCredential));
                    DeclareProducers(send, identity.AgentTopic, agentId);
                    send.UseOutbox();
                });
                mbb.AddChildBus(ControlBus, control =>
                {
                    control.WithProviderServiceBus(config => UseTokens(config, identity, provider => provider.ListenCredential));
                    DeclareControlConsumers(control, identity.ControlTopic, identity.ControlSubscription);
                });
            }
            mbb.AddServicesFromAssemblyContaining<PauseAgentHandler>();
            mbb.AddJsonSerializer();
            mbb.UseOutbox();
            mbb.AddOutboxUsingDbContext<AgentDbContext>(options =>
            {
                options.PostgreSqlSettings.DatabaseSchemaName = "agent";
                options.MaintainSequence = true;
                options.MaxDeliveryAttempts = int.MaxValue;
                options.MessageTypeResolver = new OutboxMessageTypeResolver(options.MessageTypeResolver);
                options.PollIdleSleep = settings.OutboxPollIdleSleep;
                // Each poll locks the oldest messages in timestamp order and sends them as Service Bus batches.
                // The bulk send reports only a delivered prefix: the first failed batch stops the rest, and the failed
                // messages and every later one stay pending, so a failed oldest message is never overtaken.
                options.PollBatchSize = settings.OutboxPollBatchSize;
                // Delivered messages are purged an hour after they were written; pending ones are never touched. Each run
                // deletes in batches until nothing old is left. A short age matters during replays, which write millions of
                // rows within hours (after the dev legacy replays, three-day retention held 1.2M delivered rows, 1.1 GiB, in timing).
                options.MessageCleanup = new OutboxMessageCleanupSettings
                {
                    Enabled = true,
                    BatchSize = 1000,
                    Age = TimeSpan.FromHours(1),
                    Interval = TimeSpan.FromMinutes(10)
                };
            });
        });
        // Count deliveries and failures per poll; registered after AddSlimMessageBus so it replaces the outbox's own registration.
        services.Replace(ServiceDescriptor.Scoped<IOutboxMessageRepository<PostgreSqlOutboxMessage>>(provider =>
            new InstrumentedOutboxRepository(provider.GetRequiredService<IPostgreSqlMessageOutboxRepository>(),
                provider.GetRequiredService<Metrics>(), provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<OutboxBusRoute>())));
        services.AddHostedService(provider => ActivatorUtilities.CreateInstance<OutboxMonitor>(provider, settings.OutboxSampleInterval));

        services.AddDbContextFactory<AgentDbContext>(options => UseAgentDb(options, configuration.GetConnectionString("AgentDb")));

        services.AddScoped<MessagingService>();
        services.AddSingleton<Metrics>();
        services.AddSingleton<IAgentCapabilityProvider, PauseResumeCapabilityProvider>();
        services.AddSingleton<AgentPauseState>();
        services.AddSingleton<CapabilityReporter>();
        services.AddHostedService(provider => provider.GetRequiredService<CapabilityReporter>());

        services.AddOptions<ReplayOptions>().Bind(configuration.GetSection(ReplayOptions.Section));
        services.AddSingleton<AgentStoreReplayCapabilityProvider>();
        services.AddSingleton<IAgentCapabilityProvider>(provider => provider.GetRequiredService<AgentStoreReplayCapabilityProvider>());
        services.AddSingleton<SourceReplayCapabilityProvider>();
        services.AddSingleton<IAgentCapabilityProvider>(provider => provider.GetRequiredService<SourceReplayCapabilityProvider>());
        services.AddSingleton<IOutboxBacklog, PostgreSqlOutboxBacklog>();
        services.AddSingleton<PassingReplayService>();
        services.AddSingleton<PassingReplayWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<PassingReplayWorker>());

        //services.ConfigureApiClient(configuration);

        return builder;
    }

    /// <summary>Child bus that publishes to the agent topic (enrolled mode); outbox messages are routed to it.</summary>
    internal const string SendBus = "agent-send";
    /// <summary>Child bus that consumes the agent's control subscription (enrolled mode).</summary>
    internal const string ControlBus = "agent-control";

    private static ServiceBusClientOptions ClientOptions() => new()
    {
        RetryOptions = new ServiceBusRetryOptions
        {
            Mode = ServiceBusRetryMode.Exponential,
            MaxRetries = 2,
            Delay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(5),
            TryTimeout = TimeSpan.FromSeconds(10)
        }
    };

    private static void UseTokens(ServiceBusMessageBusSettings config, AgentIdentity identity,
        Func<AgentTokenProvider, Azure.AzureSasCredential> credential)
    {
        var fullyQualifiedNamespace = identity.FullyQualifiedNamespace!;
        // Required by the provider's settings check; the client below is built from the token instead.
        config.ConnectionString = $"Endpoint=sb://{fullyQualifiedNamespace}/";
        config.TopologyProvisioning.Enabled = false;
        config.ClientFactory = (services, _) =>
            new ServiceBusClient(fullyQualifiedNamespace, credential(services.GetRequiredService<AgentTokenProvider>()), ClientOptions());
    }

    private static void DeclareProducers(MessageBusBuilder mbb, string topic, string agentId)
    {
        ProduceForAgent<InstallationLayoutEvent>(mbb, topic, agentId);
        ProduceForAgent<LoopConfigEvent>(mbb, topic, agentId);
        ProduceForAgent<LoopStatusV1>(mbb, topic, agentId);
        mbb.Produce<PassingObservedV1>(x => x
            .DefaultTopic(topic)
            .WithModifier((message, sbMessage) =>
            {
                sbMessage.SessionId = $"{message.TransponderType}_{message.TransponderId}";
                sbMessage.MessageId = $"{agentId}:{message.SourcePassingId}";
            }));
        ProduceForAgent<SegmentConfigEvent>(mbb, topic, agentId);
        ProduceForAgent<SystemConfigEvent>(mbb, topic, agentId);
        ProduceForAgent<AgentCapabilitiesV1>(mbb, topic, agentId);
        ProduceForAgent<PassingReplayStatusV1>(mbb, topic, agentId);
    }

    private static void ProduceForAgent<T>(MessageBusBuilder mbb, string topic, string agentId) =>
        mbb.Produce<T>(x => x
            .DefaultTopic(topic)
            .WithModifier((_, sbMessage) => sbMessage.SessionId = agentId));

    // Commands arrive on the control topic, on the agent's own subscription. The Timing processor's
    // AgentSubscriptionReconciler creates it with a correlation filter on the AgentId application property; agents only read it.
    private static void DeclareControlConsumers(MessageBusBuilder mbb, string topic, string subscription)
    {
        ConsumeControl<PauseAgentCommand, PauseAgentHandler>(mbb, topic, subscription);
        ConsumeControl<ResumeAgentCommand, ResumeAgentHandler>(mbb, topic, subscription);
        ConsumeControl<ReportCapabilitiesCommandV1, ReportCapabilitiesHandler>(mbb, topic, subscription);
        ConsumeControl<ReplayPassingsCommandV1, ReplayPassingsHandler>(mbb, topic, subscription);
    }

    private static void ConsumeControl<TCommand, THandler>(MessageBusBuilder mbb, string topic, string subscription)
        where THandler : class, IConsumer<TCommand>
    {
        mbb.Consume<TCommand>(x => x
            .Topic(topic)
            .WithConsumer<THandler>()
            .SubscriptionName(subscription)
            .Instances(1));
    }

    private static void UseAgentDb(DbContextOptionsBuilder options, string? connectionString)
    {
        options.UseNpgsql(connectionString, x => { x.MigrationsHistoryTable("__Migrations", "agent"); });
        options.UseSnakeCaseNamingConvention();
    }

    private static HttpClient CreateApiClient(string apiUrl) =>
        new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            BaseAddress = new Uri(apiUrl.EndsWith('/') ? apiUrl : apiUrl + "/"),
            Timeout = TimeSpan.FromSeconds(30)
        };

    /// <summary>
    /// Enrolls, or loads the stored identity, before the bus is configured: the agent ID and entity names are part of the
    /// bus configuration. Applies the agent store migrations first, since the identity lives there.
    /// </summary>
    private static AgentIdentity EnrollAtStartup(IConfiguration configuration, AgentOptions options)
    {
        var connectionString = configuration.GetConnectionString("AgentDb");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("ConnectionStrings:AgentDb is not set; the agent stores its identity there.");
        var dbOptions = new DbContextOptionsBuilder<AgentDbContext>();
        UseAgentDb(dbOptions, connectionString);
        using (var db = new AgentDbContext(dbOptions.Options)) db.Database.Migrate();

        using var loggers = LoggerFactory.Create(logging => logging.AddSimpleConsole());
        using var http = CreateApiClient(options.ApiUrl!);
        var enrollment = new AgentEnrollment(new AgentIdentityStore(() => new AgentDbContext(dbOptions.Options)),
            new AgentEnrollmentClient(http), TimeProvider.System, loggers.CreateLogger("VeloTime.Agent.Enrollment"));
        return enrollment.EnsureEnrolledAsync(options.EnrollmentCode, CancellationToken.None).GetAwaiter().GetResult();
    }

    public static async Task RunAgent(this HostApplicationBuilder builder)
    {
        var host = builder.Build();

        host.ApplyMigrations();

        await host.RunAsync();
    }
}

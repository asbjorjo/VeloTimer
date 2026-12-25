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
using VeloTime.Agent.Atmosphere;
using VeloTime.Agent.Capabilities;
using VeloTime.Agent.Configuration;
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

    /// <summary>
    /// Reports <typeparamref name="T"/> as the agent's settings section <paramref name="section"/> (or as its group
    /// <paramref name="group"/>), so an administrator sets them in Admin, and binds it from
    /// <paramref name="configurationPath"/> (default: the section name; keys are case-insensitive). Call after
    /// <see cref="ConfigureAgent(IHostApplicationBuilder, string?)"/>. Read the settings through
    /// <c>IOptionsMonitor&lt;T&gt;</c> to follow changes, and mark those read once with <see cref="Configuration.RestartRequiredAttribute"/>.
    /// See docs/agent-remote-configuration-plan.md, section 2.
    /// </summary>
    public static IHostApplicationBuilder AddAgentSettings<T>(this IHostApplicationBuilder builder, string section,
        string? configurationPath = null, string? group = null) where T : class, new()
    {
        if (!builder.Properties.TryGetValue(typeof(AgentSettingsRegistry), out var value) || value is not AgentSettingsRegistry registry)
            throw new InvalidOperationException("Call ConfigureAgent before AddAgentSettings.");
        if (section == AgentConfiguration.AgentSection)
            throw new ArgumentException($"The {AgentConfiguration.AgentSection} section belongs to the agent library.", nameof(section));
        var path = configurationPath ?? section;
        registry.Add<T>(section, path, group);
        builder.Services.AddOptions<T>().Bind(builder.Configuration.GetSection(path));
        if (builder.Properties.TryGetValue(typeof(RemoteConfigurationProvider), out var provider) && provider is RemoteConfigurationProvider remote)
            CheckStartupCandidate(registry, remote, (IConfigurationRoot)builder.Configuration);
        return builder;
    }

    /// <summary>
    /// Re-checks the start-up version once an agent section is registered. When it fails the agent's own settings, the
    /// next candidate (the cached copy) that passes everything is used instead, provided its library settings are the
    /// same: ConfigureAgent already read those for the bus and outbox. The failure is reported as Rejected.
    /// </summary>
    internal static void CheckStartupCandidate(AgentSettingsRegistry registry, RemoteConfigurationProvider remote, IConfigurationRoot configuration)
    {
        if (remote.Current is not { } current) return;
        var errors = registry.Validate(configuration, current);
        if (errors.Count == 0) return;
        var library = LibrarySettings(registry, current);
        foreach (var candidate in remote.Candidates.Where(c => c.Version != current.Version))
        {
            if (!library.SequenceEqual(LibrarySettings(registry, candidate))) continue;
            if (registry.Validate(remote.Preview(configuration, registry.Flatten(candidate)), candidate).Count > 0) continue;
            remote.Apply(candidate);
            remote.StartupRejection ??= (current.Version, errors, current);
            return;
        }
        // No usable alternative: the worker rejects the running version at start and keeps the gate closed.
    }

    private static List<(string Key, string? Value)> LibrarySettings(AgentSettingsRegistry registry, AgentConfigurationV1 version) =>
        registry.Flatten(version).Where(pair => pair.Value.Path.StartsWith(AgentConfiguration.AgentSection + ".", StringComparison.Ordinal))
            .Select(pair => (pair.Key.ToUpperInvariant(), pair.Value.Value)).OrderBy(pair => pair.Item1, StringComparer.Ordinal).ToList();

    /// <param name="enroll">Replaces start-up enrollment in tests.</param>
    /// <param name="loadConfiguration">Replaces the start-up configuration fetch in tests; without it, tests that replace enrollment start with none.</param>
    internal static IHostApplicationBuilder ConfigureAgent(this IHostApplicationBuilder builder, string? agentType,
        Func<IConfiguration, AgentOptions, AgentIdentity>? enroll,
        Func<IConfiguration, AgentOptions, AgentIdentity, IReadOnlyList<AgentConfigurationV1>>? loadConfiguration = null)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        configuration.AddEnvironmentVariables("VELOTIME_");

        _env = builder.Environment;

        // Settings the platform can set (docs/agent-remote-configuration-plan.md): the library's own section first.
        var registry = new AgentSettingsRegistry();
        builder.Properties[typeof(AgentSettingsRegistry)] = registry;
        registry.Add<AgentReportingSettings>(AgentConfiguration.AgentSection, AgentOptions.Section, "reporting");
        registry.Add<AgentConfigurationOptions>(AgentConfiguration.AgentSection, AgentConfigurationOptions.Section, "configuration");
        registry.Add<ReplayOptions>(AgentConfiguration.AgentSection, ReplayOptions.Section, "replay");
        registry.Add<AgentOutboxSettings>(AgentConfiguration.AgentSection, MessageBusOptions.Section, "outbox");
        registry.Add<AgentLoggingSettings>(AgentConfiguration.AgentSection, "Logging:LogLevel", "logging");
        // Sensors are registered after this, so the report looks for them when it is made.
        registry.Add(typeof(AtmosphericSensorOptions), AgentConfiguration.AgentSection, AtmosphericSensorOptions.Section, "atmosphericSensor",
            () => services.Any(service => service.ServiceType == typeof(IAtmosphericSensor)));
        services.AddSingleton(registry);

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

        // Agent:AgentId (VELOTIME_Agent__AgentId); VELOTIME_AGENT stays as an alias.
        var configuredAgentId = agentSettings.AgentId is { Length: > 0 } id ? id : configuration.GetValue("VELOTIME_AGENT", string.Empty) ?? string.Empty;
        AgentIdentity? identity = null;
        RemoteConfigurationProvider? remote = null;
        Uri? apiUrl = null;
        string agentId;
        // Static mode (tests and local development) is a Service Bus connection string without enrollment settings.
        // Everything else is enrolled mode: a first start needs Agent:EnrollmentCode, later starts reuse the stored identity.
        var staticMode = !string.IsNullOrWhiteSpace(configuration.GetConnectionString(MessageBusOptions.ConnectionStringProperty))
            && string.IsNullOrWhiteSpace(agentSettings.ApiUrl) && string.IsNullOrWhiteSpace(agentSettings.EnrollmentCode);
        if (!staticMode)
        {
            // Enrolled mode (docs/agent-onboarding-plan.md, section 5, and docs/agent-remote-configuration-plan.md,
            // section 1): only the agent ID and the enrollment code are local. The code carries the API address; the
            // Service Bus entities come from enrollment, and the bus connects with short-lived tokens.
            if (configuredAgentId.Length == 0)
                throw new ArgumentException(
                    "Set Agent:AgentId (VELOTIME_Agent__AgentId) to the installation's agent ID and, on the first start, Agent:EnrollmentCode " +
                    "(VELOTIME_Agent__EnrollmentCode) to the code from Admin → Timing installations → Agent access. Tests and local " +
                    "development can use static mode instead: VELOTIME_AGENT and ConnectionStrings:MessageBus.");
            identity = (enroll ?? EnrollAtStartup)(configuration, agentSettings);
            agentId = identity.AgentId;
            if (configuredAgentId != agentId)
                throw new InvalidOperationException(
                    $"Agent:AgentId is {configuredAgentId}, but the enrollment code belongs to agent {agentId}. Use the code issued for {configuredAgentId}.");
            apiUrl = identity.ApiUrl is { } stored ? new Uri(stored)
                : !string.IsNullOrWhiteSpace(agentSettings.ApiUrl) ? new Uri(agentSettings.ApiUrl.EndsWith('/') ? agentSettings.ApiUrl : agentSettings.ApiUrl + "/")
                : throw new InvalidOperationException($"Agent {agentId} has no API address. Set Agent:ApiUrl or enroll with a new code.");

            // The configuration from the platform (or the cached copy) goes in before anything below reads settings.
            loadConfiguration ??= enroll is null ? LoadConfigurationAtStartup : (_, _, _) => [];
            remote = new RemoteConfigurationProvider(registry, null);
            RemoteConfigurationProvider.Insert(configuration, remote);
            builder.Properties[typeof(RemoteConfigurationProvider)] = remote;
            // Only the library's section is registered yet, and it is what the bus and outbox read below: a version
            // whose library settings fail is passed over for the next candidate (the cached copy), and reported.
            // AddAgentSettings checks again with each agent section (CheckStartupCandidate).
            remote.Candidates = loadConfiguration(configuration, agentSettings, identity);
            foreach (var candidate in remote.Candidates)
            {
                var errors = registry.Validate(remote.Preview((IConfigurationRoot)configuration, registry.Flatten(candidate)), candidate);
                if (errors.Count == 0)
                {
                    remote.Apply(candidate);
                    break;
                }
                remote.StartupRejection ??= (candidate.Version, errors, candidate);
            }
        }
        else
        {
            agentId = configuredAgentId;
            if (agentId == string.Empty)
            {
                throw new ArgumentException(
                    "Static mode (ConnectionStrings:MessageBus) needs VELOTIME_AGENT or Agent:AgentId. Deployed agents set Agent:AgentId " +
                    "and Agent:EnrollmentCode instead.");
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
        services.AddOptions<AgentConfigurationOptions>().Bind(configuration.GetSection(AgentConfigurationOptions.Section));
        if (identity is not null)
        {
            services.AddSingleton(identity);
            services.AddSingleton(_ => new AgentEnrollmentClient(CreateApiClient(apiUrl!)));
            services.AddSingleton(remote!);
            services.AddSingleton(new AgentConfigurationGate());
            services.AddSingleton<IAgentConfigurationGate>(provider => provider.GetRequiredService<AgentConfigurationGate>());
            services.AddSingleton(_ => new AgentConfigurationClient(CreateApiClient(apiUrl!)));
            services.AddSingleton(provider => new AgentConfigurationCache(
                () => provider.GetRequiredService<IDbContextFactory<AgentDbContext>>().CreateDbContext(), identity.AgentSecret,
                provider.GetRequiredService<TimeProvider>()));
            services.AddSingleton<AgentConfigurationWorker>();
            services.AddHostedService(provider => provider.GetRequiredService<AgentConfigurationWorker>());
            services.AddSingleton<AgentTokenProvider>();
            // Before the message bus's hosted service, so the first token is usually in place when the bus connects.
            services.AddHostedService(provider => provider.GetRequiredService<AgentTokenProvider>());
            services.AddSingleton(new OutboxBusRoute(SendBus));
        }
        else
        {
            services.AddSingleton(new OutboxBusRoute(null));
            // Static mode (local development and tests) takes no remote configuration: the agent runs on its local settings.
            services.AddSingleton<IAgentConfigurationGate>(new AgentConfigurationGate(open: true));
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
        // Sensors at the track (docs/atmospheric-conditions-plan.md, phase 4): read and sent when an agent registers one.
        services.AddOptions<AtmosphericSensorOptions>().Bind(configuration.GetSection(AtmosphericSensorOptions.Section));
        services.AddSingleton<IAgentCapabilityProvider, AtmosphericSensorCapabilityProvider>();
        services.AddHostedService<AtmosphericSensorWorker>();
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
        ProduceForAgent<AtmosphericReadingV1>(mbb, topic, agentId);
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
        ConsumeControl<ConfigurationChangedV1, ConfigurationChangedHandler>(mbb, topic, subscription);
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

    private static HttpClient CreateApiClient(Uri apiUrl) =>
        new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            BaseAddress = apiUrl,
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
        var store = new AgentIdentityStore(() => new AgentDbContext(dbOptions.Options));
        var apiUrl = AgentEnrollment.ResolveApiUrl(store.GetAsync(CancellationToken.None).GetAwaiter().GetResult(), options.EnrollmentCode, options.ApiUrl);
        using var http = CreateApiClient(apiUrl);
        var enrollment = new AgentEnrollment(store, new AgentEnrollmentClient(http), TimeProvider.System, loggers.CreateLogger("VeloTime.Agent.Enrollment"));
        return enrollment.EnsureEnrolledAsync(options.EnrollmentCode, CancellationToken.None, apiUrl).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Fetches the configuration once before the host is built (5 seconds at most), so settings read at start-up see it.
    /// Returns the candidates in order: the platform's version, then the cached copy (the last version that ran). None
    /// saved on the platform yet means no candidates.
    /// </summary>
    private static IReadOnlyList<AgentConfigurationV1> LoadConfigurationAtStartup(IConfiguration configuration, AgentOptions options, AgentIdentity identity)
    {
        var dbOptions = new DbContextOptionsBuilder<AgentDbContext>();
        UseAgentDb(dbOptions, configuration.GetConnectionString("AgentDb"));
        var cache = new AgentConfigurationCache(() => new AgentDbContext(dbOptions.Options), identity.AgentSecret, TimeProvider.System);
        using var loggers = LoggerFactory.Create(logging => logging.AddSimpleConsole());
        var logger = loggers.CreateLogger("VeloTime.Agent.Configuration");
        try
        {
            using var http = CreateApiClient(new Uri(identity.ApiUrl ?? options.ApiUrl!));
            http.Timeout = TimeSpan.FromSeconds(5);
            var fetched = new AgentConfigurationClient(http).GetAsync(identity.AgentSecret, null, CancellationToken.None).GetAwaiter().GetResult();
            logger.LogInformation("The platform has configuration version {Version}.", fetched?.Version ?? 0);
            if (fetched is not { Version: > 0 }) return [];
            var last = cache.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
            return last is null || last.Version == fetched.Version ? [fetched] : [fetched, last];
        }
        catch (Exception exception)
        {
            // Even a refused secret: the token provider reports that; the agent still starts and shows up as waiting.
            var cached = cache.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
            logger.LogWarning(exception, cached is null
                ? "Could not fetch the configuration and none is cached; starting without one."
                : "Could not fetch the configuration; starting with cached version {Version}.", cached?.Version);
            return cached is null ? [] : [cached];
        }
    }

    public static async Task RunAgent(this HostApplicationBuilder builder)
    {
        var host = builder.Build();

        host.ApplyMigrations();

        await host.RunAsync();
    }
}

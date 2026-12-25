using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using VeloTime.Agent;
using VeloTime.Agent.Atmosphere;
using VeloTime.Agent.Configuration;
using VeloTime.Agent.Dummy;
using VeloTime.Agent.Enrollment;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Model;
using VeloTime.Agent.Replay;
using VeloTime.Agent.Service;
using Assert = Xunit.Assert;

namespace VeloTime.Workers.Test;

/// <summary>Remote configuration in the agent library (docs/agent-remote-configuration-plan.md, phase 2).</summary>
[Collection(nameof(ExitCodeCollection))]
public sealed class AgentRemoteConfigurationTests
{
    [Fact]
    public void LibrarySourceAndDummySchemas_PassTheDialectCheck_AndCarryTheirAnnotations()
    {
        using var host = Host((AgentConfigurationV1?)null, agent: "source");
        var schemas = host.Services.GetRequiredService<AgentSettingsRegistry>().Schemas();
        Assert.Equal(["agent", "source"], schemas.Keys.Order());
        foreach (var (section, schema) in schemas)
            Assert.Empty(AgentConfigurationSchemaValidator.CheckSchema(section, schema));

        var source = schemas["source"].GetProperty("properties");
        var connection = source.GetProperty("connectionString");
        Assert.True(connection.GetProperty(AgentConfiguration.Keywords.Secret).GetBoolean());
        Assert.True(connection.GetProperty(AgentConfiguration.Keywords.Restart).GetBoolean());
        Assert.Equal("Source database", connection.GetProperty("title").GetString());
        Assert.False(connection.TryGetProperty("default", out _));
        Assert.Equal("^[a-z0-9-]+$", source.GetProperty("trackSlug").GetProperty("pattern").GetString());
        Assert.Equal("sola-arena", source.GetProperty("trackSlug").GetProperty("default").GetString());
        Assert.Equal((100, 10000), (source.GetProperty("pageSize").GetProperty("minimum").GetInt32(), source.GetProperty("pageSize").GetProperty("maximum").GetInt32()));
        Assert.Equal("date-time", source.GetProperty("cutoverUtc").GetProperty("format").GetString());
        Assert.Equal("time-span", source.GetProperty("startupRetry").GetProperty("format").GetString());
        Assert.Equal("00:00:30", source.GetProperty("startupRetry").GetProperty("default").GetString());
        Assert.Equal(["trackSlug"], schemas["source"].GetProperty("required").EnumerateArray().Select(n => n.GetString()));

        var agent = schemas["agent"].GetProperty("properties");
        Assert.Equal(["configuration", "logging", "outbox", "replay", "reporting"], agent.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(1, agent.GetProperty("replay").GetProperty("properties").GetProperty("chunkSize").GetProperty("minimum").GetInt32());
        Assert.True(agent.GetProperty("outbox").GetProperty("properties").GetProperty("outboxPollBatchSize")
            .GetProperty(AgentConfiguration.Keywords.Restart).GetBoolean());
        Assert.Contains("Warning", agent.GetProperty("logging").GetProperty("properties").GetProperty("default").GetProperty("enum")
            .EnumerateArray().Select(o => o.ToString()));

        using var dummyHost = Host((AgentConfigurationV1?)null, agent: "dummy");
        var dummy = dummyHost.Services.GetRequiredService<AgentSettingsRegistry>().Schemas()["dummy"];
        Assert.Empty(AgentConfigurationSchemaValidator.CheckSchema("dummy", dummy));
        Assert.Equal(["Cycling", "Skating"], dummy.GetProperty("properties").GetProperty("profile").GetProperty("enum").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal("object", dummy.GetProperty("properties").GetProperty("replaySource").GetProperty("type").GetString());
    }

    [Fact]
    public void SensorInterval_IsReportedOnlyByAgentsWithASensor()
    {
        using var host = Host((AgentConfigurationV1?)null, agent: "source",
            services: services => services.AddSingleton<IAtmosphericSensor>(new SilentSensor()));
        var schema = host.Services.GetRequiredService<AgentSettingsRegistry>().Schemas()["agent"];
        Assert.Empty(AgentConfigurationSchemaValidator.CheckSchema("agent", schema));
        var interval = schema.GetProperty("properties").GetProperty("atmosphericSensor").GetProperty("properties").GetProperty("interval");
        Assert.Equal("time-span", interval.GetProperty("format").GetString());
        Assert.Equal("00:01:00", interval.GetProperty("default").GetString());
        Assert.False(interval.TryGetProperty(AgentConfiguration.Keywords.Restart, out _));

        using var without = Host((AgentConfigurationV1?)null, agent: "source");
        Assert.False(without.Services.GetRequiredService<AgentSettingsRegistry>().Schemas()["agent"]
            .GetProperty("properties").TryGetProperty("atmosphericSensor", out _));
    }

    [Fact]
    public async Task SensorInterval_ComesFromThePlatformAndIsFollowedLive()
    {
        var client = new FakeConfigurationClient();
        var source = new { trackSlug = "sola-arena", connectionString = "Host=v1" };
        AgentConfigurationV1 Every(int version, string interval) =>
            Configuration(version, new { source, agent = new { atmosphericSensor = new { interval } } });
        var sensor = new SilentSensor();
        var time = new TimerRecorder();
        using var host = Host(Every(1, "00:00:30"), agent: "source", services: services =>
        {
            services.AddSingleton<AgentConfigurationClient>(client);
            services.AddSingleton<AgentConfigurationCache>(new MemoryCache());
            services.AddSingleton<IAtmosphericSensor>(sensor);
        });
        var configurations = host.Services.GetRequiredService<AgentConfigurationWorker>();
        await configurations.CheckStartingVersionAsync(CancellationToken.None);
        using var sensors = ActivatorUtilities.CreateInstance<AtmosphericSensorWorker>(host.Services, time);
        await sensors.StartAsync(CancellationToken.None);
        await sensor.Read.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([TimeSpan.FromSeconds(30)], time.Periods);

        client.Next = Every(2, "00:05:00");
        await configurations.FetchAsync(CancellationToken.None);
        Assert.Equal((2, AgentConfiguration.States.Applied), Last(client));
        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)], time.Periods);

        // Outside 10 seconds to 10 minutes: the nearest limit.
        client.Next = Every(3, "00:20:00");
        await configurations.FetchAsync(CancellationToken.None);
        Assert.Equal((3, AgentConfiguration.States.Applied), Last(client));
        Assert.Equal(TimeSpan.FromMinutes(10), time.Periods[^1]);
        await sensors.StopAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData("00:00:05", 10)]
    [InlineData("00:15:00", 600)]
    public async Task LocalSensorIntervalOutsideTheLimits_DoesNotStopTheAgent(string local, int seconds)
    {
        var client = new FakeConfigurationClient();
        var sensor = new SilentSensor();
        var time = new TimerRecorder();
        using var host = Host(Configuration(1, new { source = new { trackSlug = "sola-arena", connectionString = "Host=v1" } }), agent: "source",
            services: services =>
            {
                services.AddSingleton<AgentConfigurationClient>(client);
                services.AddSingleton<AgentConfigurationCache>(new MemoryCache());
                services.AddSingleton<IAtmosphericSensor>(sensor);
            }, local: new() { ["Agent:AtmosphericSensor:Interval"] = local });
        await host.Services.GetRequiredService<AgentConfigurationWorker>().CheckStartingVersionAsync(CancellationToken.None);
        Assert.Equal((1, AgentConfiguration.States.Applied), Last(client));
        using var sensors = ActivatorUtilities.CreateInstance<AtmosphericSensorWorker>(host.Services, time);
        await sensors.StartAsync(CancellationToken.None);
        await sensor.Read.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([TimeSpan.FromSeconds(seconds)], time.Periods);
        await sensors.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void SettingsOutsideTheDialect_FailWhenAdded()
    {
        var registry = new AgentSettingsRegistry();
        var error = Assert.Throws<InvalidOperationException>(() => registry.Add<Unsupported>("x2", "X2"));
        Assert.Contains("Unsupported cannot be reported", error.Message);
        Assert.Empty(registry.Schemas());
    }

    [Fact]
    public void RemoteValuesBindThroughOptions_BelowLocalSettings_WhichAreReported()
    {
        using var host = Host(Configuration(1, new
        {
            source = new { trackSlug = "other-track", pageSize = 500, connectionString = "Host=v1" },
            agent = new { replay = new { chunkSize = 7, agentStoreMaxRange = "2.00:00:00" }, logging = new { veloTime = "Debug" } }
        }), agent: "source", local: new() { ["Source:PageSize"] = "2000" });

        var source = host.Services.GetRequiredService<IOptions<SourceOptions>>().Value;
        Assert.Equal(("other-track", 2000, "Host=v1"), (source.TrackSlug, source.PageSize, source.ConnectionString));
        var replay = host.Services.GetRequiredService<IOptionsMonitor<ReplayOptions>>().CurrentValue;
        Assert.Equal((7, TimeSpan.FromDays(2)), (replay.ChunkSize, replay.AgentStoreMaxRange));
        Assert.Equal("Debug", host.Services.GetRequiredService<IConfiguration>()["Logging:LogLevel:VeloTime"]);

        var remote = host.Services.GetRequiredService<RemoteConfigurationProvider>();
        Assert.Equal(["source.pageSize"], remote.LocalOverrides((IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>()));
    }

    [Fact]
    public async Task Worker_AppliesLiveSettingsLive_RejectsInvalidVersions_AndKeepsTheRunningOne()
    {
        var client = new FakeConfigurationClient();
        var cache = new MemoryCache();
        var source = new { trackSlug = "sola-arena", connectionString = "Host=v1" };
        using var host = Host(Configuration(1, new { source }), agent: "source", services: services =>
        {
            services.AddSingleton<AgentConfigurationClient>(client);
            services.AddSingleton<AgentConfigurationCache>(cache);
        }, local: new() { ["Agent:Replay:ChunkPause"] = "00:00:01" });
        var worker = host.Services.GetRequiredService<AgentConfigurationWorker>();
        var replay = host.Services.GetRequiredService<IOptionsMonitor<ReplayOptions>>();
        var capabilityChanges = 0;
        host.Services.GetRequiredService<AgentStoreReplayCapabilityProvider>().CapabilityChanged += (_, _) => capabilityChanges++;

        await worker.CheckStartingVersionAsync(CancellationToken.None);
        Assert.True(host.Services.GetRequiredService<IAgentConfigurationGate>().IsOpen);
        Assert.Equal((1, AgentConfiguration.States.Applied), Last(client));
        Assert.Equal(1, cache.Saved?.Version);

        // Live settings apply without a restart; a local setting is reported, not changed. A new replay range is
        // reported to the platform as a capability change.
        client.Next = Configuration(2, new { source, agent = new { replay = new { chunkSize = 9, chunkPause = "00:00:05", agentStoreMaxRange = "10.00:00:00" } } });
        await worker.FetchAsync(CancellationToken.None);
        Assert.Equal((2, AgentConfiguration.States.Applied), Last(client));
        Assert.Equal(["agent.replay.chunkPause"], client.Statuses[^1].LocalOverrides);
        Assert.Equal((9, TimeSpan.FromSeconds(1)), (replay.CurrentValue.ChunkSize, replay.CurrentValue.ChunkPause));
        Assert.Equal(2, cache.Saved?.Version);
        Assert.Equal(1, client.KnownVersions[^1]);
        Assert.Equal(1, capabilityChanges);

        // Unchanged (304) does nothing.
        client.Next = null;
        await worker.FetchAsync(CancellationToken.None);
        Assert.Equal(2, client.KnownVersions[^1]);
        Assert.Equal(2, client.Statuses.Count);

        // An invalid version is rejected and the running one kept; it is not reported again on the next poll.
        client.Next = Configuration(3, new { source = new { trackSlug = "sola-arena", connectionString = "Host=v1", pageSize = 50 }, agent = new { replay = new { chunkSize = 11 } } });
        await worker.FetchAsync(CancellationToken.None);
        Assert.Equal((3, AgentConfiguration.States.Rejected), Last(client));
        Assert.Contains(client.Statuses[^1].Errors!, e => e.StartsWith("source.pageSize:", StringComparison.Ordinal));
        Assert.Equal(9, replay.CurrentValue.ChunkSize);
        Assert.Equal(2, cache.Saved?.Version);
        await worker.FetchAsync(CancellationToken.None);
        Assert.Equal(3, client.Statuses.Count);
    }

    [Fact]
    public async Task Worker_WaitsWithoutConfiguration_AndRestartsWithExitCode75ForRestartSettings()
    {
        var client = new FakeConfigurationClient();
        var cache = new MemoryCache();
        using var host = Host((AgentConfigurationV1?)null, agent: "source", services: services =>
        {
            services.AddSingleton<AgentConfigurationClient>(client);
            services.AddSingleton<AgentConfigurationCache>(cache);
        });
        var worker = host.Services.GetRequiredService<AgentConfigurationWorker>();

        // Nothing saved yet: the agent waits, and its own workers with it.
        await worker.CheckStartingVersionAsync(CancellationToken.None);
        Assert.False(host.Services.GetRequiredService<IAgentConfigurationGate>().IsOpen);
        Assert.Equal((0, AgentConfiguration.States.WaitingForConfiguration), Last(client));

        // The source settings are read once, so the first version is stored and applied by restarting.
        client.Next = Configuration(1, new { source = new { trackSlug = "other-track", connectionString = "Host=v1" } });
        try
        {
            await worker.FetchAsync(CancellationToken.None);
            Assert.Equal((1, AgentConfiguration.States.RestartPending), Last(client));
            Assert.Equal(AgentConfigurationWorker.RestartExitCode, Environment.ExitCode);
            Assert.True(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
            Assert.Equal(1, cache.Saved?.Version);
            Assert.Equal(0, host.Services.GetRequiredService<RemoteConfigurationProvider>().Version);
        }
        finally
        {
            Environment.ExitCode = 0;
        }
    }

    [Fact]
    public async Task ARestartSettingSetLocally_NeedsNoRestartWhenTheRemoteVersionFirstSetsIt()
    {
        var client = new FakeConfigurationClient();
        var source = new { trackSlug = "sola-arena", connectionString = "Host=v1" };
        using var host = Host(Configuration(1, new { source }), agent: "source",
            services: services =>
            {
                services.AddSingleton<AgentConfigurationClient>(client);
                services.AddSingleton<AgentConfigurationCache>(new MemoryCache());
            }, local: new() { ["Source:PageSize"] = "2000" });
        var worker = host.Services.GetRequiredService<AgentConfigurationWorker>();
        await worker.CheckStartingVersionAsync(CancellationToken.None);

        client.Next = Configuration(2, new { source = new { trackSlug = "sola-arena", connectionString = "Host=v1", pageSize = 500 } });
        await worker.FetchAsync(CancellationToken.None);
        Assert.Equal((2, AgentConfiguration.States.Applied), Last(client));
        Assert.Equal(["source.pageSize"], client.Statuses[^1].LocalOverrides);
    }

    [Fact]
    public async Task AVersionWhoseLibrarySettingsFail_IsPassedOverAtStartUpForTheCachedOne()
    {
        var client = new FakeConfigurationClient();
        var source = new { trackSlug = "sola-arena", connectionString = "Host=v1" };
        var fetched = Configuration(6, new { source, agent = new { outbox = new { outboxPollIdleSleep = "00:00:00" } } });
        var cached = Configuration(5, new { source, agent = new { outbox = new { outboxPollIdleSleep = "00:00:02" } } });
        using var host = Host([fetched, cached], agent: "source", services: services =>
        {
            services.AddSingleton<AgentConfigurationClient>(client);
            services.AddSingleton<AgentConfigurationCache>(new MemoryCache());
        });

        Assert.Equal(5, host.Services.GetRequiredService<RemoteConfigurationProvider>().Version);
        await host.Services.GetRequiredService<AgentConfigurationWorker>().CheckStartingVersionAsync(CancellationToken.None);
        Assert.Equal([(6, AgentConfiguration.States.Rejected), (5, AgentConfiguration.States.Applied)],
            client.Statuses.Select(s => (s.Version, s.State)));
        Assert.Contains(client.Statuses[0].Errors!, e => e.StartsWith("agent.outbox.outboxPollIdleSleep:", StringComparison.Ordinal));
        Assert.True(host.Services.GetRequiredService<IAgentConfigurationGate>().IsOpen);
    }

    [Fact]
    public async Task AVersionWhoseAgentSettingsFail_IsPassedOverAtStartUpForTheCachedOne()
    {
        var client = new FakeConfigurationClient();
        var fetched = Configuration(8, new { source = new { trackSlug = "sola-arena", connectionString = "Host=v1", startupRetry = "00:00:00" } });
        var cached = Configuration(7, new { source = new { trackSlug = "sola-arena", connectionString = "Host=v1" } });
        using var host = Host([fetched, cached], agent: "source", services: services =>
        {
            services.AddSingleton<AgentConfigurationClient>(client);
            services.AddSingleton<AgentConfigurationCache>(new MemoryCache());
        });

        Assert.Equal(7, host.Services.GetRequiredService<RemoteConfigurationProvider>().Version);
        await host.Services.GetRequiredService<AgentConfigurationWorker>().CheckStartingVersionAsync(CancellationToken.None);
        Assert.Equal([(8, AgentConfiguration.States.Rejected), (7, AgentConfiguration.States.Applied)],
            client.Statuses.Select(s => (s.Version, s.State)));
        Assert.Contains(client.Statuses[0].Errors!, e => e.StartsWith("source.startupRetry:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARejectedStartUpVersionWithoutACache_StaysTheReportedStatus()
    {
        var client = new FakeConfigurationClient();
        var fetched = Configuration(3, new { agent = new { outbox = new { outboxPollIdleSleep = "00:00:00" } } });
        using var host = Host([fetched], agent: "source", services: services => services.AddSingleton<AgentConfigurationClient>(client));

        await host.Services.GetRequiredService<AgentConfigurationWorker>().CheckStartingVersionAsync(CancellationToken.None);
        Assert.Equal([(3, AgentConfiguration.States.Rejected)], client.Statuses.Select(s => (s.Version, s.State)));
        Assert.False(host.Services.GetRequiredService<IAgentConfigurationGate>().IsOpen);
    }

    [Fact]
    public async Task ARejectedVersion_ReportsTheLocalOverridesOfItsOwnSettings()
    {
        var client = new FakeConfigurationClient();
        var source = new { trackSlug = "sola-arena", connectionString = "Host=v1" };
        using var host = Host(Configuration(1, new { source }), agent: "source",
            services: services => services.AddSingleton<AgentConfigurationClient>(client),
            local: new() { ["Source:PageSize"] = "500" });
        var worker = host.Services.GetRequiredService<AgentConfigurationWorker>();
        await worker.CheckStartingVersionAsync(CancellationToken.None);
        Assert.Empty(client.Statuses[^1].LocalOverrides);

        await worker.ApplyAsync(Configuration(2, new { source = new { trackSlug = "Not A Slug", connectionString = "Host=v1", pageSize = 2000 } }), CancellationToken.None);
        Assert.Equal((2, AgentConfiguration.States.Rejected), Last(client));
        Assert.Equal(["source.pageSize"], client.Statuses[^1].LocalOverrides);
    }

    [Fact]
    public void NestedSettings_AreValidatedWithTheirPaths()
    {
        var registry = new AgentSettingsRegistry();
        registry.Add<WithNested>("x2", "X2");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["X2:Decoder:Port"] = "0"
        }).Build();
        Assert.Contains(registry.Validate(configuration), e => e.StartsWith("x2.decoder.port:", StringComparison.Ordinal));
    }

    [Fact]
    public void Lists_MustDefaultToEmpty_AndCannotBeShortenedBelowLocalEntries()
    {
        var registry = new AgentSettingsRegistry();
        var error = Assert.Throws<InvalidOperationException>(() => registry.Add<DefaultedList>("x2", "X2"));
        Assert.Contains("must default to empty", error.Message);

        registry.Add<ListAndChoice>("x2", "X2");
        var schema = registry.Schemas()["x2"];
        Assert.Empty(AgentConfigurationSchemaValidator.CheckSchema("x2", schema));
        Assert.Equal([1, 2], schema.GetProperty("properties").GetProperty("lanes").GetProperty("enum").EnumerateArray().Select(o => o.GetInt32()));

        var version = Configuration(1, new { x2 = new { tags = new[] { "a" }, lanes = 2 } });
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["X2:Tags:0"] = "local-0", ["X2:Tags:1"] = "local-1", ["X2:Tags:2"] = "local-2"
        }).AddInMemoryCollection(registry.Flatten(version).ToDictionary(p => p.Key, p => p.Value.Value)).Build();
        Assert.Contains(registry.Validate(configuration, version), e => e.StartsWith("x2.tags: 2 more entries", StringComparison.Ordinal));
    }

    [Fact]
    public void ListsOfRecords_AreReportedAsObjectItems_BindByIndex_AndValidatePerRecord()
    {
        var registry = new AgentSettingsRegistry();
        registry.Add<WithSources>("p3", "P3");
        var schema = registry.Schemas()["p3"];
        Assert.Empty(AgentConfigurationSchemaValidator.CheckSchema("p3", schema));
        var items = schema.GetProperty("properties").GetProperty("sources").GetProperty("items");
        Assert.Equal("object", items.GetProperty("type").GetString());
        Assert.False(items.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["host"], items.GetProperty("required").EnumerateArray().Select(n => n.GetString()));
        var source = items.GetProperty("properties");
        Assert.Equal(5403, source.GetProperty("port").GetProperty("default").GetInt32());
        Assert.Equal(65535, source.GetProperty("port").GetProperty("maximum").GetInt32());
        Assert.Equal(["integer", "null"], source.GetProperty("rtcUtcOffsetMinutes").GetProperty("type").EnumerateArray().Select(t => t.GetString()));
        Assert.True(schema.GetProperty("properties").GetProperty("sources").GetProperty(AgentConfiguration.Keywords.Restart).GetBoolean());

        var version = Configuration(1, new { p3 = new { sources = new object[] { new { host = "10.0.0.1", rtcUtcOffsetMinutes = 60 }, new { host = "10.0.0.2", port = 5404 } } } });
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(registry.Flatten(version).ToDictionary(p => p.Key, p => p.Value.Value)).Build();
        Assert.Empty(registry.Validate(configuration, version));
        var bound = configuration.GetSection("P3").Get<WithSources>()!;
        Assert.Equal([("10.0.0.1", 5403, (int?)60), ("10.0.0.2", 5404, null)], bound.Sources.Select(s => (s.Host, s.Port, s.RtcUtcOffsetMinutes)));
        Assert.All(registry.Flatten(version).Values, setting => Assert.Equal(("p3.sources", true), (setting.Path, setting.Restart)));

        // A local setting inside a remote record would merge into it, so the version is refused.
        var merged = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["P3:Sources:1:RtcUtcOffsetMinutes"] = "-60"
        }).AddInMemoryCollection(registry.Flatten(version).ToDictionary(p => p.Key, p => p.Value.Value)).Build();
        Assert.Equal(["p3.sources[1].rtcUtcOffsetMinutes: also set in the agent's local files; remove it there to set this list here."],
            registry.Validate(merged, version));

        var invalid = Configuration(2, new { p3 = new { sources = new object[] { new { host = "10.0.0.1" }, new { host = "10.0.0.2", port = 0 } } } });
        var invalidConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(registry.Flatten(invalid).ToDictionary(p => p.Key, p => p.Value.Value)).Build();
        Assert.Contains(registry.Validate(invalidConfiguration, invalid), e => e.StartsWith("p3.sources[1].port:", StringComparison.Ordinal));
    }

    [Fact]
    public void RecordListsOfTheSameType_InterfaceTypedLists_AndEmptyRecords()
    {
        var registry = new AgentSettingsRegistry();
        registry.Add<TwoSourceLists>("p3", "P3");
        var schema = registry.Schemas()["p3"];
        Assert.Empty(AgentConfigurationSchemaValidator.CheckSchema("p3", schema));
        foreach (var list in new[] { "primary", "backup" })
        {
            var items = schema.GetProperty("properties").GetProperty(list).GetProperty("items");
            Assert.False(items.TryGetProperty("$ref", out _));
            Assert.Equal(["host"], items.GetProperty("required").EnumerateArray().Select(n => n.GetString()));
        }

        // Records in an interface-typed list are validated too; an empty record would be lost, so it is refused.
        var version = Configuration(1, new { p3 = new { primary = new object[] { new { host = "a" } }, backup = new object[] { new { host = "b", port = 0 }, new { } } } });
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(registry.Flatten(version).ToDictionary(p => p.Key, p => p.Value.Value)).Build();
        var errors = registry.Validate(configuration, version);
        Assert.Contains("p3.backup[1]: set at least one setting.", errors);
        Assert.Contains(errors, e => e.StartsWith("p3.backup[0].port:", StringComparison.Ordinal));
    }

    [Fact]
    public void SecretsOnRecordSettings_FailWhenAdded()
    {
        var registry = new AgentSettingsRegistry();
        var error = Assert.Throws<InvalidOperationException>(() => registry.Add<WithSecretSource>("p3", "P3"));
        Assert.Contains("p3.sources[].password: item settings cannot be secret", error.Message);
    }

    [Fact]
    public async Task StartingVersionThatFailsHere_IsRejectedAndKeepsTheGateClosed()
    {
        var client = new FakeConfigurationClient();
        using var host = Host(Configuration(4, new { source = new { trackSlug = "Not A Slug" } }), agent: "source",
            services: services => services.AddSingleton<AgentConfigurationClient>(client));
        await host.Services.GetRequiredService<AgentConfigurationWorker>().CheckStartingVersionAsync(CancellationToken.None);
        Assert.Equal((4, AgentConfiguration.States.Rejected), Last(client));
        Assert.False(host.Services.GetRequiredService<IAgentConfigurationGate>().IsOpen);
    }

    [Fact]
    public void StaticModeRunsOnLocalSettings_WithTheGateOpen()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["VELOTIME_AGENT"] = "dummy-local",
            ["ConnectionStrings:AgentDb"] = "Host=localhost;Database=agent;Username=test;Password=test",
            ["ConnectionStrings:MessageBus"] = "Endpoint=sb://localhost/;SharedAccessKeyName=k;SharedAccessKey=a2V5"
        });
        builder.Services.AddSingleton<IControlService, NoControl>();
        builder.ConfigureAgent("Dummy");
        using var services = builder.Services.BuildServiceProvider();
        Assert.True(services.GetRequiredService<IAgentConfigurationGate>().IsOpen);
        Assert.Null(services.GetService<AgentConfigurationWorker>());
    }

    [Fact]
    public void CacheIsEncryptedWithTheAgentSecret()
    {
        var configuration = Configuration(5, new { source = new { connectionString = "Host=v1;Password=pw" } });
        var payload = AgentConfigurationCache.Protect(configuration, "vta_secret-1");
        Assert.StartsWith("v1:", payload);
        // Not "pw": two characters turn up in random base64 often enough to fail now and then.
        Assert.DoesNotContain("Password=pw", payload);
        var read = AgentConfigurationCache.Unprotect(payload, "vta_secret-1")!;
        Assert.Equal(5, read.Version);
        Assert.Equal("Host=v1;Password=pw", read.Sections["source"].GetProperty("connectionString").GetString());
        Assert.Null(AgentConfigurationCache.Unprotect(payload, "vta_secret-2"));
        Assert.Null(AgentConfigurationCache.Unprotect("v1:not-base64", "vta_secret-1"));
    }

    private static (int, string) Last(FakeConfigurationClient client) => (client.Statuses[^1].Version, client.Statuses[^1].State);

    private static AgentConfigurationV1 Configuration(int version, object sections) => new()
    {
        Version = version,
        Sections = JsonSerializer.SerializeToElement(sections).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
    };

    /// <summary>An enrolled agent (enrollment and the start-up fetch replaced), built into a host.</summary>
    private static IHost Host(AgentConfigurationV1? configuration, string agent, Action<IServiceCollection>? services = null,
        Dictionary<string, string?>? local = null) =>
        Host(configuration is null ? [] : [configuration], agent, services, local);

    private static IHost Host(List<AgentConfigurationV1> candidates, string agent, Action<IServiceCollection>? services = null,
        Dictionary<string, string?>? local = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:AgentDb"] = "Host=localhost;Database=agent;Username=test;Password=test",
            ["Agent:AgentId"] = "agent-a",
            ["Agent:ApiUrl"] = "http://timing.invalid/",
            ["Agent:Replay:AgentStoreEnabled"] = "false"
        };
        foreach (var (key, value) in local ?? []) settings[key] = value;
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddSingleton<IControlService, NoControl>();
        builder.ConfigureAgent(agent, (_, _) => AgentEnrollmentTests.Identity("agent-a"), (_, _, _) => candidates);
        if (agent == "source") builder.AddAgentSettings<SourceOptions>("source", SourceOptions.Section);
        else
        {
            builder.AddAgentSettings<DummyOptions>("dummy", DummyOptions.Section);
            builder.AddAgentSettings<DummyReplaySourceOptions>("dummy", DummyReplaySourceOptions.Section, group: "replaySource");
        }
        services?.Invoke(builder.Services);
        return builder.Build();
    }

    /// <summary>A database-backed source's settings: a secret, a required pattern, a range and restart-only values.</summary>
    private sealed class SourceOptions
    {
        public const string Section = "Source";

        [System.ComponentModel.DataAnnotations.Display(Name = "Source database", Description = "Connection string of the source database.")]
        [AgentSecret, RestartRequired]
        public string? ConnectionString { get; set; }

        [System.ComponentModel.DataAnnotations.Display(Name = "Track", Description = "Track slug whose passings are replayed.")]
        [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.RegularExpression("^[a-z0-9-]+$"), RestartRequired]
        public string TrackSlug { get; set; } = "sola-arena";

        [System.ComponentModel.DataAnnotations.Display(Name = "Cut-over (UTC)", Description = "Nothing at or after it is read.")]
        [RestartRequired]
        public DateTime? CutoverUtc { get; set; }

        [System.ComponentModel.DataAnnotations.Display(Name = "Page size", Description = "Rows read per query.")]
        [System.ComponentModel.DataAnnotations.Range(100, 10_000), RestartRequired]
        public int PageSize { get; set; } = 1000;

        [System.ComponentModel.DataAnnotations.Display(Name = "Start-up retry", Description = "Wait between start-up attempts.")]
        [System.ComponentModel.DataAnnotations.Range(typeof(TimeSpan), "00:00:01", "01:00:00"), RestartRequired]
        public TimeSpan StartupRetry { get; set; } = TimeSpan.FromSeconds(30);
    }

    private sealed class WithNested
    {
        public DecoderSettings Decoder { get; set; } = new();
    }

    private sealed class DecoderSettings
    {
        [System.ComponentModel.DataAnnotations.Range(1, 65535)]
        public int Port { get; set; } = 3097;
    }

    private sealed class DefaultedList
    {
        public List<string> Tags { get; set; } = ["default"];
    }

    private sealed class ListAndChoice
    {
        public List<string> Tags { get; set; } = [];

        [System.ComponentModel.DataAnnotations.AllowedValues(1, 2)]
        public int Lanes { get; set; } = 1;
    }

    private sealed class WithSources
    {
        [RestartRequired]
        public List<SourceSettings> Sources { get; set; } = [];
    }

    private sealed class SourceSettings
    {
        [System.ComponentModel.DataAnnotations.Required]
        public string Host { get; set; } = "";

        [System.ComponentModel.DataAnnotations.Range(1, 65535)]
        public int Port { get; set; } = 5403;

        public int? RtcUtcOffsetMinutes { get; set; }
    }

    private sealed class TwoSourceLists
    {
        public List<SourceSettings> Primary { get; set; } = [];
        public IList<SourceSettings> Backup { get; set; } = new List<SourceSettings>();
    }

    private sealed class WithSecretSource
    {
        public List<SecretSource> Sources { get; set; } = [];
    }

    private sealed class SecretSource
    {
        [AgentSecret]
        public string Password { get; set; } = "";
    }

    private sealed class Unsupported
    {
        public Dictionary<string, string> Levels { get; set; } = [];
    }

    private sealed class SilentSensor : IAtmosphericSensor
    {
        private readonly TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Completes on the first read, when the worker follows its settings.</summary>
        public Task Read => read.Task;

        public Task<AtmosphericReading?> ReadAsync(CancellationToken cancellationToken)
        {
            read.TrySetResult();
            return Task.FromResult<AtmosphericReading?>(null);
        }
    }

    /// <summary>Records the periods the worker's timer gets; it never ticks.</summary>
    private sealed class TimerRecorder : TimeProvider
    {
        public List<TimeSpan> Periods { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Periods.Add(period);
            return new Timer(this);
        }

        private sealed class Timer(TimerRecorder recorder) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (period > TimeSpan.Zero) recorder.Periods.Add(period);
                return true;
            }
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class NoControl : IControlService
    {
        public Task PauseAgent() => Task.CompletedTask;
        public Task ResumeAgent() => Task.CompletedTask;
    }

    private sealed class FakeConfigurationClient() : AgentConfigurationClient(new HttpClient())
    {
        public AgentConfigurationV1? Next { get; set; }
        public List<int?> KnownVersions { get; } = [];
        public List<AgentConfigurationStatusV1> Statuses { get; } = [];

        public override Task<AgentConfigurationV1?> GetAsync(string agentSecret, int? knownVersion, CancellationToken cancellationToken)
        {
            KnownVersions.Add(knownVersion);
            return Task.FromResult(Next);
        }

        public override Task ReportSchemaAsync(string agentSecret, AgentConfigurationSchemaReportV1 report, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public override Task ReportStatusAsync(string agentSecret, AgentConfigurationStatusV1 status, CancellationToken cancellationToken)
        {
            Statuses.Add(status);
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryCache() : AgentConfigurationCache(() => null!, "vta_secret-1", TimeProvider.System)
    {
        public AgentConfigurationV1? Saved { get; private set; }
        public override Task<AgentConfigurationV1?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);
        public override Task SaveAsync(AgentConfigurationV1 configuration, CancellationToken cancellationToken)
        {
            Saved = configuration;
            return Task.CompletedTask;
        }
    }
}

/// <summary>Tests that set <see cref="Environment.ExitCode"/> run alone.</summary>
[CollectionDefinition(nameof(ExitCodeCollection), DisableParallelization = true)]
public sealed class ExitCodeCollection;

using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using VeloTime.Agent;
using VeloTime.Agent.Configuration;
using VeloTime.Agent.Dummy;
using VeloTime.Agent.Enrollment;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Legacy;
using VeloTime.Agent.Replay;
using VeloTime.Agent.Service;
using Assert = Xunit.Assert;

namespace VeloTime.Workers.Test;

/// <summary>Remote configuration in the agent library (docs/agent-remote-configuration-plan.md, phase 2).</summary>
[Collection(nameof(ExitCodeCollection))]
public sealed class AgentRemoteConfigurationTests
{
    [Fact]
    public void LibraryLegacyAndDummySchemas_PassTheDialectCheck_AndCarryTheirAnnotations()
    {
        using var host = Host(configuration: null, agent: "legacy");
        var schemas = host.Services.GetRequiredService<AgentSettingsRegistry>().Schemas();
        Assert.Equal(["agent", "legacy"], schemas.Keys.Order());
        foreach (var (section, schema) in schemas)
            Assert.Empty(AgentConfigurationSchemaValidator.CheckSchema(section, schema));

        var legacy = schemas["legacy"].GetProperty("properties");
        var connection = legacy.GetProperty("connectionString");
        Assert.True(connection.GetProperty(AgentConfiguration.Keywords.Secret).GetBoolean());
        Assert.True(connection.GetProperty(AgentConfiguration.Keywords.Restart).GetBoolean());
        Assert.Equal("v1 database", connection.GetProperty("title").GetString());
        Assert.False(connection.TryGetProperty("default", out _));
        Assert.Equal("^[a-z0-9-]+$", legacy.GetProperty("trackSlug").GetProperty("pattern").GetString());
        Assert.Equal("sola-arena", legacy.GetProperty("trackSlug").GetProperty("default").GetString());
        Assert.Equal((100, 10000), (legacy.GetProperty("pageSize").GetProperty("minimum").GetInt32(), legacy.GetProperty("pageSize").GetProperty("maximum").GetInt32()));
        Assert.Equal("date-time", legacy.GetProperty("cutoverUtc").GetProperty("format").GetString());
        Assert.Equal("time-span", legacy.GetProperty("startupRetry").GetProperty("format").GetString());
        Assert.Equal("00:00:30", legacy.GetProperty("startupRetry").GetProperty("default").GetString());
        Assert.Equal(["trackSlug"], schemas["legacy"].GetProperty("required").EnumerateArray().Select(n => n.GetString()));

        var agent = schemas["agent"].GetProperty("properties");
        Assert.Equal(["configuration", "logging", "outbox", "replay", "reporting"], agent.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(1, agent.GetProperty("replay").GetProperty("properties").GetProperty("chunkSize").GetProperty("minimum").GetInt32());
        Assert.True(agent.GetProperty("outbox").GetProperty("properties").GetProperty("outboxPollBatchSize")
            .GetProperty(AgentConfiguration.Keywords.Restart).GetBoolean());
        Assert.Contains("Warning", agent.GetProperty("logging").GetProperty("properties").GetProperty("default").GetProperty("enum")
            .EnumerateArray().Select(o => o.ToString()));

        using var dummyHost = Host(configuration: null, agent: "dummy");
        var dummy = dummyHost.Services.GetRequiredService<AgentSettingsRegistry>().Schemas()["dummy"];
        Assert.Empty(AgentConfigurationSchemaValidator.CheckSchema("dummy", dummy));
        Assert.Equal(["Cycling", "Skating"], dummy.GetProperty("properties").GetProperty("profile").GetProperty("enum").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal("object", dummy.GetProperty("properties").GetProperty("replaySource").GetProperty("type").GetString());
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
            legacy = new { trackSlug = "other-track", pageSize = 500, connectionString = "Host=v1" },
            agent = new { replay = new { chunkSize = 7, agentStoreMaxRange = "2.00:00:00" }, logging = new { veloTime = "Debug" } }
        }), agent: "legacy", local: new() { ["Legacy:PageSize"] = "2000" });

        var legacy = host.Services.GetRequiredService<IOptions<LegacyOptions>>().Value;
        Assert.Equal(("other-track", 2000, "Host=v1"), (legacy.TrackSlug, legacy.PageSize, legacy.ConnectionString));
        var replay = host.Services.GetRequiredService<IOptionsMonitor<ReplayOptions>>().CurrentValue;
        Assert.Equal((7, TimeSpan.FromDays(2)), (replay.ChunkSize, replay.AgentStoreMaxRange));
        Assert.Equal("Debug", host.Services.GetRequiredService<IConfiguration>()["Logging:LogLevel:VeloTime"]);

        var remote = host.Services.GetRequiredService<RemoteConfigurationProvider>();
        Assert.Equal(["legacy.pageSize"], remote.LocalOverrides((IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>()));
    }

    [Fact]
    public async Task Worker_AppliesLiveSettingsLive_RejectsInvalidVersions_AndKeepsTheRunningOne()
    {
        var client = new FakeConfigurationClient();
        var cache = new MemoryCache();
        var legacy = new { trackSlug = "sola-arena", connectionString = "Host=v1" };
        using var host = Host(Configuration(1, new { legacy }), agent: "legacy", services: services =>
        {
            services.AddSingleton<AgentConfigurationClient>(client);
            services.AddSingleton<AgentConfigurationCache>(cache);
        }, local: new() { ["Agent:Replay:ChunkPause"] = "00:00:01" });
        var worker = host.Services.GetRequiredService<AgentConfigurationWorker>();
        var replay = host.Services.GetRequiredService<IOptionsMonitor<ReplayOptions>>();

        await worker.CheckStartingVersionAsync(CancellationToken.None);
        Assert.True(host.Services.GetRequiredService<IAgentConfigurationGate>().IsOpen);
        Assert.Equal((1, AgentConfiguration.States.Applied), Last(client));

        // Live settings apply without a restart; a local setting is reported, not changed.
        client.Next = Configuration(2, new { legacy, agent = new { replay = new { chunkSize = 9, chunkPause = "00:00:05" } } });
        await worker.FetchAsync(CancellationToken.None);
        Assert.Equal((2, AgentConfiguration.States.Applied), Last(client));
        Assert.Equal(["agent.replay.chunkPause"], client.Statuses[^1].LocalOverrides);
        Assert.Equal((9, TimeSpan.FromSeconds(1)), (replay.CurrentValue.ChunkSize, replay.CurrentValue.ChunkPause));
        Assert.Equal(2, cache.Saved?.Version);
        Assert.Equal(1, client.KnownVersions[^1]);

        // Unchanged (304) does nothing.
        client.Next = null;
        await worker.FetchAsync(CancellationToken.None);
        Assert.Equal(2, client.KnownVersions[^1]);
        Assert.Equal(2, client.Statuses.Count);

        // An invalid version is rejected and the running one kept; it is not reported again on the next poll.
        client.Next = Configuration(3, new { legacy = new { trackSlug = "sola-arena", connectionString = "Host=v1", pageSize = 50 }, agent = new { replay = new { chunkSize = 11 } } });
        await worker.FetchAsync(CancellationToken.None);
        Assert.Equal((3, AgentConfiguration.States.Rejected), Last(client));
        Assert.Contains(client.Statuses[^1].Errors!, e => e.StartsWith("legacy.pageSize:", StringComparison.Ordinal));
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
        using var host = Host(null, agent: "legacy", services: services =>
        {
            services.AddSingleton<AgentConfigurationClient>(client);
            services.AddSingleton<AgentConfigurationCache>(cache);
        });
        var worker = host.Services.GetRequiredService<AgentConfigurationWorker>();

        // Nothing saved yet: the agent waits, and its own workers with it.
        await worker.CheckStartingVersionAsync(CancellationToken.None);
        Assert.False(host.Services.GetRequiredService<IAgentConfigurationGate>().IsOpen);
        Assert.Equal((0, AgentConfiguration.States.WaitingForConfiguration), Last(client));

        // The legacy settings are read once, so the first version is stored and applied by restarting.
        client.Next = Configuration(1, new { legacy = new { trackSlug = "other-track", connectionString = "Host=v1" } });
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
    public async Task StartingVersionThatFailsHere_IsRejectedAndKeepsTheGateClosed()
    {
        var client = new FakeConfigurationClient();
        using var host = Host(Configuration(4, new { legacy = new { trackSlug = "Not A Slug" } }), agent: "legacy",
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
        var configuration = Configuration(5, new { legacy = new { connectionString = "Host=v1;Password=pw" } });
        var payload = AgentConfigurationCache.Protect(configuration, "vta_secret-1");
        Assert.StartsWith("v1:", payload);
        Assert.DoesNotContain("pw", payload);
        var read = AgentConfigurationCache.Unprotect(payload, "vta_secret-1")!;
        Assert.Equal(5, read.Version);
        Assert.Equal("Host=v1;Password=pw", read.Sections["legacy"].GetProperty("connectionString").GetString());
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
        Dictionary<string, string?>? local = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:AgentDb"] = "Host=localhost;Database=agent;Username=test;Password=test",
            ["Agent:ApiUrl"] = "http://timing.invalid/",
            ["Agent:Replay:AgentStoreEnabled"] = "false"
        };
        foreach (var (key, value) in local ?? []) settings[key] = value;
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddSingleton<IControlService, NoControl>();
        builder.ConfigureAgent(agent, (_, _) => AgentEnrollmentTests.Identity("agent-a"), (_, _, _) => configuration);
        if (agent == "legacy") builder.AddAgentSettings<LegacyOptions>("legacy", LegacyOptions.Section);
        else
        {
            builder.AddAgentSettings<DummyOptions>("dummy", DummyOptions.Section);
            builder.AddAgentSettings<DummyReplaySourceOptions>("dummy", DummyReplaySourceOptions.Section, group: "replaySource");
        }
        services?.Invoke(builder.Services);
        return builder.Build();
    }

    private sealed class Unsupported
    {
        public Dictionary<string, string> Levels { get; set; } = [];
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

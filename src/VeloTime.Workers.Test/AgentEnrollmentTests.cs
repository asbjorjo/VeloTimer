using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using VeloTime.Agent;
using VeloTime.Agent.Capabilities;
using VeloTime.Agent.Enrollment;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Control;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Service;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.TestSupport;
using Assert = Xunit.Assert;

namespace VeloTime.Workers.Test;

/// <summary>Agent enrollment and tokens (docs/agent-onboarding-plan.md, section 5, and the plan's Tests section).</summary>
public sealed class AgentEnrollmentTests
{
    private const string Code = "VT-ABCDE-FGHIJ-KLMNO-PQRS2";

    [Fact]
    public async Task FirstStartEnrollsAndStoresTheIdentity_RestartReusesItWithoutCallingTheApi()
    {
        var store = new MemoryStore();
        var client = new FakeEnrollmentClient();
        var identity = await Enrollment(store, client).EnsureEnrolledAsync(Code, CancellationToken.None);

        Assert.Equal(("agent-a", "vta_secret-1", "velotime.servicebus.windows.net"), (identity.AgentId, identity.AgentSecret, identity.FullyQualifiedNamespace));
        Assert.Equal(("velotime-agent", AgentControl.Topic, "agent-a"), (identity.AgentTopic, identity.ControlTopic, identity.ControlSubscription));
        Assert.Equal([Code], client.EnrolledCodes);
        Assert.Same(identity, store.Saved);

        // Same code still configured (case and dashes don't matter), or none at all: the stored identity is reused.
        var again = await Enrollment(store, client).EnsureEnrolledAsync("vtabcde fghij-klmno-pqrs2", CancellationToken.None);
        var withoutCode = await Enrollment(store, client).EnsureEnrolledAsync(null, CancellationToken.None);
        Assert.Equal(("vta_secret-1", "vta_secret-1"), (again.AgentSecret, withoutCode.AgentSecret));
        Assert.Single(client.EnrolledCodes);
    }

    [Fact]
    public async Task ANewCodeEnrollsAgainAndReplacesTheSecret()
    {
        var store = new MemoryStore();
        var client = new FakeEnrollmentClient();
        await Enrollment(store, client).EnsureEnrolledAsync(Code, CancellationToken.None);

        var identity = await Enrollment(store, client).EnsureEnrolledAsync("VT-22222-22222-22222-22222", CancellationToken.None);

        Assert.Equal("vta_secret-2", identity.AgentSecret);
        Assert.Equal("vta_secret-2", store.Saved!.AgentSecret);
        Assert.Equal(2, client.EnrolledCodes.Count);
    }

    [Fact]
    public async Task AUsedOrExpiredCodeFailsStartUpWithAClearMessage()
    {
        var client = new FakeEnrollmentClient { RefuseEnrollment = true };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Enrollment(new MemoryStore(), client).EnsureEnrolledAsync(Code, CancellationToken.None));
        Assert.Contains("Ask the administrator for a new code", error.Message);
        Assert.Contains("Agent:EnrollmentCode", error.Message);
    }

    [Fact]
    public async Task NoIdentityAndNoCodeFailsStartUp()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Enrollment(new MemoryStore(), new FakeEnrollmentClient()).EnsureEnrolledAsync(null, CancellationToken.None));
        Assert.Contains("VELOTIME_Agent__EnrollmentCode", error.Message);
    }

    [Fact]
    public async Task EnrollmentWithoutANamespaceLearnsItFromTheTokenRoute()
    {
        var store = new MemoryStore();
        var client = new FakeEnrollmentClient { EnrollWithoutNamespace = true };
        var identity = await Enrollment(store, client).EnsureEnrolledAsync(Code, CancellationToken.None);
        Assert.Equal("velotime.servicebus.windows.net", identity.FullyQualifiedNamespace);
        Assert.Equal("velotime.servicebus.windows.net", store.Saved!.FullyQualifiedNamespace);

        // Token service still unconfigured on a later start: fail with a message, keep the identity.
        store.Saved.FullyQualifiedNamespace = null;
        client.TokenFailure = new AgentTokenServiceException("The Timing API answered 503", HttpStatusCode.ServiceUnavailable);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Enrollment(store, client).EnsureEnrolledAsync(Code, CancellationToken.None));
        Assert.Contains("is enrolled", error.Message);
        Assert.Single(client.EnrolledCodes);
    }

    [Fact]
    public async Task RefreshUpdatesBothCredentialsInPlaceAndWaitsHalfTheLifetime()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var client = new FakeEnrollmentClient { Now = () => time.GetUtcNow().UtcDateTime };
        using var meters = new MeterCapture();
        var provider = TokenProvider(client, time, meters);
        var send = provider.SendCredential;
        var listen = provider.ListenCredential;
        Assert.True(provider.IsExpired);
        Assert.Contains("sr=sb%3A%2F%2Fvelotime.servicebus.windows.net%2Fvelotime-agent", send.Signature);
        Assert.Equal(1, meters.Gauge("velotime.agent.token.expired"));

        var delay = await provider.RefreshAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromMinutes(30), delay);
        Assert.Same(send, provider.SendCredential);
        Assert.Same(listen, provider.ListenCredential);
        Assert.Equal("send-1", send.Signature);
        Assert.Equal("listen-1", listen.Signature);
        Assert.Equal(["vta_secret-1"], client.TokenSecrets.Distinct());
        Assert.Equal(0, meters.Gauge("velotime.agent.token.expired"));

        time.Advance(TimeSpan.FromMinutes(30));
        await provider.RefreshAsync(CancellationToken.None);
        Assert.Equal(("send-2", "listen-2"), (send.Signature, listen.Signature));
    }

    [Fact]
    public async Task FailedRefreshesBackOffUpToOneMinuteAndTheGaugeShowsExpiry()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var client = new FakeEnrollmentClient { Now = () => time.GetUtcNow().UtcDateTime };
        using var meters = new MeterCapture();
        var provider = TokenProvider(client, time, meters);
        await provider.RefreshAsync(CancellationToken.None);

        client.TokenFailure = new HttpRequestException("Timing API unreachable");
        var delays = new List<TimeSpan>();
        for (var i = 0; i < 8; i++) delays.Add(await provider.RefreshAsync(CancellationToken.None));
        Assert.Equal([1, 2, 4, 8, 16, 32, 60, 60], delays.Select(d => d.TotalSeconds));
        Assert.Equal(0, meters.Gauge("velotime.agent.token.expired"));

        time.Advance(TimeSpan.FromHours(1));
        await provider.RefreshAsync(CancellationToken.None);
        Assert.Equal(1, meters.Gauge("velotime.agent.token.expired"));
        Assert.Equal("send-1", provider.SendCredential.Signature);

        // A refused secret (revoked agent) keeps retrying at the cap: an administrator can reactivate it.
        client.TokenFailure = new AgentCredentialRefusedException("The agent secret is unknown or revoked.");
        Assert.Equal(TimeSpan.FromMinutes(1), await provider.RefreshAsync(CancellationToken.None));

        client.TokenFailure = null;
        Assert.Equal(TimeSpan.FromMinutes(30), await provider.RefreshAsync(CancellationToken.None));
        Assert.Equal(0, meters.Gauge("velotime.agent.token.expired"));
    }

    [Fact]
    public async Task EnrolledAgentUsesSeparateSendAndControlBusesWithoutProvisioning()
    {
        var builder = Builder();
        builder.ConfigureAgent("Test", (_, options) =>
        {
            Assert.Equal(Code, options.EnrollmentCode);
            return Identity("agent-b");
        });
        await using var services = builder.Services.BuildServiceProvider();
        var root = services.GetRequiredService<IMasterMessageBus>();
        var composite = Assert.IsAssignableFrom<ICompositeMessageBus>(root);

        var send = Assert.IsType<ServiceBusMessageBus>(composite.GetChildBus("agent-send"));
        Assert.Empty(send.Settings.Consumers);
        Assert.Contains(send.Settings.Producers, p => p.MessageType == typeof(PassingObservedV1) && p.DefaultPath == "velotime-agent");
        Assert.Contains(send.Settings.Producers, p => p.MessageType == typeof(AgentCapabilitiesV1) && p.DefaultPath == "velotime-agent");
        Assert.False(send.ProviderSettings.TopologyProvisioning.Enabled);

        var control = Assert.IsType<ServiceBusMessageBus>(composite.GetChildBus("agent-control"));
        Assert.Empty(control.Settings.Producers);
        Assert.Equal(
            [typeof(ConfigurationChangedV1), typeof(PauseAgentCommand), typeof(ReplayPassingsCommandV1), typeof(ReportCapabilitiesCommandV1), typeof(ResumeAgentCommand)],
            control.Settings.Consumers.Select(c => c.MessageType).OrderBy(t => t.Name));
        Assert.All(control.Settings.Consumers, c =>
        {
            Assert.Equal(AgentControl.Topic, c.Path);
            Assert.Contains(c.Properties.Values, value => Equals(value, "agent-b")); // the subscription name
        });
        Assert.False(control.ProviderSettings.TopologyProvisioning.Enabled);

        // The token provider starts before the bus, and the agent ID comes from enrollment.
        var hosted = services.GetServices<IHostedService>().ToList();
        Assert.True(hosted.FindIndex(h => h is AgentTokenProvider) < hosted.FindIndex(h => h.GetType().Name == "MessageBusHostedService"));
        Assert.Equal("agent-b", services.GetRequiredService<IOptions<AgentOptions>>().Value.AgentId);
    }

    [Fact]
    public void AMismatchedVelotimeAgentFailsStartUp()
    {
        var builder = Builder();
        builder.Configuration["Agent:AgentId"] = "velotimer-v1";
        var error = Assert.Throws<InvalidOperationException>(() => builder.ConfigureAgent(null, (_, _) => Identity("x2-sola-dev")));
        Assert.Contains("belongs to agent x2-sola-dev", error.Message);
    }

    [Fact]
    public void WithoutAnAgentIdStartUpNamesBothLocalSettings()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentDb"] = "Host=localhost" });
        var error = Assert.Throws<ArgumentException>(() => builder.ConfigureAgent());
        Assert.Contains("Agent:AgentId", error.Message);
        Assert.Contains("Agent:EnrollmentCode", error.Message);
        Assert.Contains("VELOTIME_AGENT", error.Message);
    }

    [Fact]
    public void AnEnrollmentCodeWithoutAnAgentIdFailsStartUp()
    {
        var builder = Builder();
        builder.Configuration["Agent:AgentId"] = null;
        var error = Assert.Throws<ArgumentException>(() => builder.ConfigureAgent(null, (_, _) => Identity("agent-b")));
        Assert.Contains("Agent:AgentId", error.Message);
    }

    [Fact]
    public async Task EnrollmentSendsOnlyTheSecretAndStoresTheAddress()
    {
        var store = new MemoryStore();
        var client = new FakeEnrollmentClient();
        var code = AgentEnrollmentCode.Create(new Uri("https://api.veloti.me/"), "ABCDE-FGHIJ-KLMNO-PQRS2");
        var apiUrl = AgentEnrollment.ResolveApiUrl(null, code, null);

        var identity = await Enrollment(store, client).EnsureEnrolledAsync(code, CancellationToken.None, apiUrl);

        Assert.Equal(["ABCDE-FGHIJ-KLMNO-PQRS2"], client.EnrolledCodes);
        Assert.Equal("https://api.veloti.me/", identity.ApiUrl);
        // A restart without the code reuses the stored address.
        Assert.Equal("https://api.veloti.me/", AgentEnrollment.ResolveApiUrl(store.Saved, null, null).AbsoluteUri);
        // The same code still configured: stored address; Agent:ApiUrl overrides both.
        Assert.Equal("https://api.veloti.me/", AgentEnrollment.ResolveApiUrl(store.Saved, code, null).AbsoluteUri);
        Assert.Equal("http://localhost:5000/", AgentEnrollment.ResolveApiUrl(store.Saved, code, "http://localhost:5000").AbsoluteUri);
        // A new code with another address moves the agent there.
        var moved = AgentEnrollmentCode.Create(new Uri("https://api.development.veloti.me/"), "22222-22222-22222-22222");
        Assert.Equal("https://api.development.veloti.me/", AgentEnrollment.ResolveApiUrl(store.Saved, moved, null).AbsoluteUri);
    }

    [Theory]
    [InlineData("http://api.veloti.me/", false)]
    [InlineData("http://localhost:5100/", true)]
    [InlineData("http://module-timing-api/", true)]
    [InlineData("http://[2606:4700:4700::1111]/", false)]
    [InlineData("http://[::1]:5100/", true)]
    [InlineData("https://api.veloti.me/", true)]
    public void CodeAddressesMustBeHttpsOutsideLocalhostAndTheCluster(string address, bool accepted)
    {
        var code = AgentEnrollmentCode.Create(new Uri(address), "ABCDE-FGHIJ-KLMNO-PQRS2");
        if (accepted) Assert.Equal(address, AgentEnrollment.ResolveApiUrl(null, code, null).AbsoluteUri);
        else Assert.Contains("not https", Assert.Throws<InvalidOperationException>(() => AgentEnrollment.ResolveApiUrl(null, code, null)).Message);
    }

    [Fact]
    public void CodesWithoutAnAddressOrDamagedOnesSayWhatToDo()
    {
        Assert.Contains("carries no API address", Assert.Throws<InvalidOperationException>(() => AgentEnrollment.ResolveApiUrl(null, Code, null)).Message);
        Assert.Contains("incomplete", Assert.Throws<InvalidOperationException>(() => AgentEnrollment.ResolveApiUrl(null, "VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw", null)).Message);
        Assert.Contains("damaged", Assert.Throws<InvalidOperationException>(() => AgentEnrollment.ResolveApiUrl(null, "VT1.!!!.ABCDE", null)).Message);
        Assert.Contains("not enrolled yet", Assert.Throws<InvalidOperationException>(() => AgentEnrollment.ResolveApiUrl(null, null, null)).Message);
        // Enrolled before the address was stored: one start with Agent:ApiUrl, or a new code.
        Assert.Contains("Agent:ApiUrl", Assert.Throws<InvalidOperationException>(() => AgentEnrollment.ResolveApiUrl(Identity("agent-a"), null, null)).Message);
    }

    [Fact]
    public void CodeFormatRoundTripsTheAddressAndSecret()
    {
        var code = AgentEnrollmentCode.Create(new Uri("https://api.veloti.me/"), "ABCDE-FGHIJ-KLMNO-PQRS2");
        Assert.Equal("VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2", code);
        Assert.Equal((new Uri("https://api.veloti.me/"), "ABCDE-FGHIJ-KLMNO-PQRS2"), AgentEnrollmentCode.Parse(" " + code + " "));
        Assert.Equal(((Uri?)null, Code), AgentEnrollmentCode.Parse(Code));
    }

    [PostgreSqlOutboxFact]
    public async Task StartUpEnrollsOnceAgainstTheApiAndARestartReusesTheStoredCredential()
    {
        var admin = IntegrationEnvironment.Get("VELOTIME_TEST_OUTBOX_POSTGRES")!;
        var database = $"agent_enroll_{Guid.NewGuid():N}";
        await Execute(admin, $"CREATE DATABASE {database}");
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString;
            using var api = new FakeTimingApi();

            for (var start = 0; start < 2; start++)
            {
                var builder = Host.CreateApplicationBuilder();
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:AgentDb"] = connection,
                    ["Agent:AgentId"] = "agent-a",
                    // The code carries the API address (docs/agent-remote-configuration-plan.md, section 1); the
                    // second start has neither, only the stored identity.
                    ["Agent:EnrollmentCode"] = start == 0 ? AgentEnrollmentCode.Create(new Uri(api.Url), "ABCDE-FGHIJ-KLMNO-PQRS2") : null
                });
                builder.ConfigureAgent();
                await using var services = builder.Services.BuildServiceProvider();
                Assert.Equal("agent-a", services.GetRequiredService<IOptions<AgentOptions>>().Value.AgentId);
            }

            Assert.Equal(1, api.Enrollments);
            await using var check = new NpgsqlConnection(connection);
            await check.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT agent_id || ' ' || agent_secret || ' ' || api_url FROM agent.identity", check);
            Assert.Equal($"agent-a vta_from-api {new Uri(api.Url).AbsoluteUri}", await command.ExecuteScalarAsync());
            Assert.Equal(["ABCDE-FGHIJ-KLMNO-PQRS2"], api.EnrolledCodes);
        }
        finally
        {
            await Execute(admin, $"DROP DATABASE {database} WITH (FORCE)");
        }
    }

    internal static AgentIdentity Identity(string agentId) => new()
    {
        AgentId = agentId,
        AgentSecret = "vta_secret-1",
        EnrollmentCodeHash = AgentEnrollment.HashCode(Code),
        FullyQualifiedNamespace = "velotime.servicebus.windows.net",
        AgentTopic = "velotime-agent",
        ControlTopic = AgentControl.Topic,
        ControlSubscription = agentId,
        EnrolledAtUtc = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc)
    };

    private static HostApplicationBuilder Builder()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AgentDb"] = "Host=localhost;Database=agent;Username=test;Password=test",
            ["Agent:AgentId"] = "agent-b",
            ["Agent:ApiUrl"] = "http://timing.invalid/",
            ["Agent:EnrollmentCode"] = Code,
            ["Agent:Replay:AgentStoreEnabled"] = "false"
        });
        builder.Services.AddSingleton<IControlService, NoControl>();
        return builder;
    }

    private static AgentEnrollment Enrollment(IAgentIdentityStore store, AgentEnrollmentClient client) =>
        new(store, client, TimeProvider.System, NullLogger.Instance);

    private static AgentTokenProvider TokenProvider(AgentEnrollmentClient client, TimeProvider time, MeterCapture meters) =>
        new(Identity("agent-a"), client, new Metrics(meters.Factory), time, NullLogger<AgentTokenProvider>.Instance);

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class NoControl : IControlService
    {
        public Task PauseAgent() => Task.CompletedTask;
        public Task ResumeAgent() => Task.CompletedTask;
    }

    private sealed class MemoryStore : IAgentIdentityStore
    {
        public AgentIdentity? Saved { get; private set; }
        public Task<AgentIdentity?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);
        public Task SaveAsync(AgentIdentity identity, CancellationToken cancellationToken)
        {
            Saved = identity;
            return Task.CompletedTask;
        }
    }

    internal sealed class FakeEnrollmentClient() : AgentEnrollmentClient(new HttpClient())
    {
        public List<string> EnrolledCodes { get; } = [];
        public List<string> TokenSecrets { get; } = [];
        public bool RefuseEnrollment { get; set; }
        public bool EnrollWithoutNamespace { get; set; }
        public Exception? TokenFailure { get; set; }
        public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;
        private int issued;

        public override Task<AgentEnrollmentDTO> EnrollAsync(string enrollmentCode, CancellationToken cancellationToken)
        {
            if (RefuseEnrollment) throw new AgentCredentialRefusedException("The enrollment code is unknown, expired or already used.");
            EnrolledCodes.Add(enrollmentCode);
            return Task.FromResult(new AgentEnrollmentDTO
            {
                AgentId = "agent-a",
                AgentSecret = $"vta_secret-{EnrolledCodes.Count}",
                FullyQualifiedNamespace = EnrollWithoutNamespace ? null : "velotime.servicebus.windows.net",
                AgentTopic = "velotime-agent",
                ControlTopic = AgentControl.Topic,
                ControlSubscription = "agent-a"
            });
        }

        public override Task<AgentTokensDTO> GetTokensAsync(string agentSecret, CancellationToken cancellationToken)
        {
            if (TokenFailure is not null) throw TokenFailure;
            TokenSecrets.Add(agentSecret);
            issued++;
            var expires = Now().AddHours(1);
            return Task.FromResult(new AgentTokensDTO
            {
                AgentId = "agent-a",
                FullyQualifiedNamespace = "velotime.servicebus.windows.net",
                AgentTopic = "velotime-agent",
                ControlTopic = AgentControl.Topic,
                ControlSubscription = "agent-a",
                Send = new AgentSasTokenDTO { Token = $"send-{issued}", ExpiresAtUtc = expires },
                Listen = new AgentSasTokenDTO { Token = $"listen-{issued}", ExpiresAtUtc = expires }
            });
        }
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset now = now;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    /// <summary>Reads the VeloTime.Agent gauges of one Metrics instance.</summary>
    private sealed class MeterCapture : IDisposable
    {
        private readonly ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        private readonly MeterListener listener = new();
        private readonly ConcurrentQueue<(string Name, double Value)> measurements = new();

        public MeterCapture()
        {
            Factory = services.GetRequiredService<IMeterFactory>();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, Factory)) l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<int>((i, v, _, _) => measurements.Enqueue((i.Name, v)));
            listener.Start();
        }

        public IMeterFactory Factory { get; }

        public double Gauge(string name)
        {
            measurements.Clear();
            listener.RecordObservableInstruments();
            return measurements.Last(m => m.Name == name).Value;
        }

        public void Dispose()
        {
            listener.Dispose();
            services.Dispose();
        }
    }

    /// <summary>The Timing API's enrollment route on a loopback port, answering one code once.</summary>
    private sealed class FakeTimingApi : IDisposable
    {
        private readonly HttpListener listener = new();
        private int enrollments;

        public FakeTimingApi()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(Url);
            listener.Start();
            _ = Task.Run(Serve);
        }

        public string Url { get; }
        public int Enrollments => Volatile.Read(ref enrollments);
        public ConcurrentQueue<string> EnrolledCodes { get; } = new();

        private async Task Serve()
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (Exception) { return; }
                var enroll = context.Request.Url!.AbsolutePath == "/api/timing/agents/enroll";
                if (enroll)
                {
                    using var request = await JsonDocument.ParseAsync(context.Request.InputStream);
                    EnrolledCodes.Enqueue(request.RootElement.GetProperty("enrollmentCode").GetString()!);
                }
                var used = !enroll || Interlocked.Increment(ref enrollments) > 1;
                context.Response.ContentType = "application/json";
                context.Response.StatusCode = used ? 401 : 200;
                var body = used
                    ? """{"detail":"The enrollment code is unknown, expired or already used."}"""
                    : JsonSerializer.Serialize(new AgentEnrollmentDTO
                    {
                        AgentId = "agent-a", AgentSecret = "vta_from-api", FullyQualifiedNamespace = "velotime.servicebus.windows.net",
                        AgentTopic = "velotime-agent", ControlTopic = AgentControl.Topic, ControlSubscription = "agent-a"
                    }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var bytes = Encoding.UTF8.GetBytes(body);
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public void Dispose() => listener.Close();
    }
}

using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using SlimMessageBus;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Outbox.PostgreSql;
using SlimMessageBus.Host.Outbox.PostgreSql.DbContext;
using SlimMessageBus.Host.Outbox.PostgreSql.Configuration;
using SlimMessageBus.Host.Serialization.SystemTextJson;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent;
using VeloTime.Agent.Model;
using VeloTime.Agent.Service;
using VeloTime.Agent.Storage;

using Assert = Xunit.Assert;
using VeloTime.TestSupport;

namespace VeloTime.Workers.Test;

public sealed class PostgreSqlOutboxFactAttribute : FactAttribute
{
    public PostgreSqlOutboxFactAttribute()
    {
        if (IntegrationEnvironment.IsMissing("VELOTIME_TEST_OUTBOX_POSTGRES"))
            Skip = "Set VELOTIME_TEST_OUTBOX_POSTGRES to run real PostgreSQL outbox tests.";
    }
}

public sealed class AgentOutboxTests : IAsyncLifetime
{
    private readonly string databaseName = $"agent_outbox_{Guid.NewGuid():N}";
    private readonly List<IHost> hosts = [];
    private readonly TestLogs logs = new();
    private readonly CommitFailure commitFailure = new();
    private readonly PassingInsertGate insertGate = new();
    private string adminConnection = "";
    private string connectionString = "";

    public async Task InitializeAsync()
    {
        adminConnection = IntegrationEnvironment.Get("VELOTIME_TEST_OUTBOX_POSTGRES") ?? "";
        if (string.IsNullOrWhiteSpace(adminConnection)) return;
        await Execute(adminConnection, $"CREATE DATABASE {databaseName}");
        connectionString = new NpgsqlConnectionStringBuilder(adminConnection) { Database = databaseName }.ConnectionString;
        await using var storage = new AgentDbContext(new DbContextOptionsBuilder<AgentDbContext>()
            .UseNpgsql(connectionString).UseSnakeCaseNamingConvention().Options);
        await storage.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var host in hosts)
        {
            await host.StopAsync();
            host.Dispose();
        }
        if (!string.IsNullOrWhiteSpace(connectionString))
            await Execute(adminConnection, $"DROP DATABASE {databaseName} WITH (FORCE)");
    }

    [PostgreSqlOutboxFact]
    public async Task LoopBatchIsDurablyAcceptedDuringBrokerOutage()
    {
        var host = await StartHost(new TestSender());
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync([Loop("first")]);
        Assert.Equal(1, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
    }

    [PostgreSqlOutboxFact]
    public async Task EnrolledAgentSendsThroughItsSendBusIncludingMessagesLeftFromStaticMode()
    {
        // Written in static mode during an outage: the message names the single root bus.
        var staticHost = await StartHost(new TestSender());
        await using (var scope = staticHost.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync([Loop("before")]);
        await staticHost.StopAsync();
        // The stopped host's outbox lock (10 s) would otherwise hold the message back; an agent restarted after a real
        // outage finds it expired. Waiting for the expiry made this test slow and, on busy CI runners, time out.
        await Execute(connectionString, "UPDATE agent.smb_outbox SET lock_instance_id = NULL, lock_expires_on = now() - interval '1 minute'");

        // After enrolling, the send child bus delivers it, then new messages, in order.
        var sender = new TestSender { Available = true };
        var host = await StartHost(sender, enrolled: true);
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync([Loop("after")]);
        await WaitUntil(() => Task.FromResult(sender.Delivered.Count == 2));
        Assert.Equal(["before", "after"], sender.Delivered.Select(m => JsonSerializer.Deserialize<LoopConfigEvent>(m.Body, JsonOptions)!.LoopId));
        Assert.All(sender.Delivered, m => Assert.Equal("test-agent", m.ApplicationProperties["AgentId"]));
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE delivery_aborted"));
    }

    [PostgreSqlOutboxFact]
    public async Task StartupCapabilityReportIsDeliveredThroughTheOutbox()
    {
        var sender = new TestSender { Available = true };
        await StartHost(sender, reportCapabilities: true);
        await WaitUntil(() => Task.FromResult(sender.Delivered.Any(m =>
            Equals(m.ApplicationProperties["MessageName"], nameof(AgentCapabilitiesV1)))));
        var message = Assert.Single(sender.Delivered, m => Equals(m.ApplicationProperties["MessageName"], nameof(AgentCapabilitiesV1)));
        Assert.Equal("test-agent", message.ApplicationProperties["AgentId"]);
        Assert.Equal("test-agent", message.SessionId);
        var report = JsonSerializer.Deserialize<AgentCapabilitiesV1>(message.Body, JsonOptions)!;
        Assert.Equal(VeloTime.Agent.Interface.AgentControl.ProtocolVersion, report.ControlProtocolVersion);
        // The test host registers an IControlService, so pause and resume are advertised, next to AgentStore replays.
        Assert.Equal([VeloTime.Agent.Interface.AgentCapabilities.PauseResume, VeloTime.Agent.Interface.AgentCapabilities.PassingReplay],
            report.Capabilities.Select(c => c.Name));
        Assert.Equal(VeloTime.Agent.Interface.PassingReplayModes.AgentStore, report.Capabilities[1].PassingReplay!.Mode);
    }

    [PostgreSqlOutboxFact]
    public async Task AgentStoreReplayRepublishesStoredPassingsThroughTheOutboxWithTheReplayHeader()
    {
        var sender = new TestSender { Available = true };
        var host = await StartHost(sender);
        var t0 = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync(Enumerable.Range(0, 5).Select(i => new Passing
            {
                Id = VeloTime.Agent.Identity.PassingId.Create("Test", i.ToString()),
                Time = t0.AddSeconds(i),
                TransponderType = "ProChip",
                TransponderId = "106187718",
                LoopId = i % 2 == 0 ? "loop-1" : "loop-2"
            }).ToList());
        }
        await WaitUntil(() => Task.FromResult(sender.Delivered.Count(m => Equals(m.ApplicationProperties["MessageName"], nameof(PassingObservedV1))) == 5));

        var replays = host.Services.GetRequiredService<VeloTime.Agent.Replay.PassingReplayService>();
        var command = new VeloTime.Agent.Interface.Messages.Control.ReplayPassingsCommandV1(Guid.NewGuid(), "test-agent",
            VeloTime.Agent.Interface.PassingReplayModes.AgentStore, t0, t0.AddMinutes(1), ["loop-1"], DateTime.UtcNow.AddMinutes(15));
        var accepted = await replays.AcceptAsync(command, CancellationToken.None);
        await replays.RunAsync(accepted!, CancellationToken.None);

        bool Replayed(ServiceBusMessage m) => m.ApplicationProperties.TryGetValue("ReplayRequestId", out var id) && Equals(id, command.RequestId.ToString());
        await WaitUntil(() => Task.FromResult(sender.Delivered.Count(Replayed) == 3));
        Assert.All(sender.Delivered.Where(Replayed), m => Assert.Equal("loop-1", JsonSerializer.Deserialize<PassingObservedV1>(m.Body, JsonOptions)!.LoopId));
        await WaitUntil(() => Task.FromResult(sender.Delivered.Any(m => Equals(m.ApplicationProperties["MessageName"], nameof(PassingReplayStatusV1))
            && JsonSerializer.Deserialize<PassingReplayStatusV1>(m.Body, JsonOptions)!.State == "Completed")));
        Assert.Equal(1, await Scalar($"SELECT count(*)::int FROM agent.replay_request WHERE request_id = '{command.RequestId}' AND state = 'Completed' AND published = 3"));
    }

    [PostgreSqlOutboxFact]
    public async Task SourceReplayStoresMissingPassingsAndPublishesAllWithACheckpoint()
    {
        var t0 = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
        var passings = Enumerable.Range(0, 4).Select(i => new Passing
        {
            Id = VeloTime.Agent.Identity.PassingId.Create("Test", "source", i.ToString()),
            Time = t0.AddSeconds(i),
            TransponderType = "ProChip",
            TransponderId = "106187718",
            LoopId = "loop-1"
        }).ToList();
        var sender = new TestSender { Available = true };
        var host = await StartHost(sender, replaySource: new ListSource(passings));
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync(passings.Take(2).ToList());

        var replays = host.Services.GetRequiredService<VeloTime.Agent.Replay.PassingReplayService>();
        var command = new VeloTime.Agent.Interface.Messages.Control.ReplayPassingsCommandV1(Guid.NewGuid(), "test-agent",
            VeloTime.Agent.Interface.PassingReplayModes.Source, t0, t0.AddMinutes(1), null, DateTime.UtcNow.AddMinutes(15));
        await replays.RunAsync((await replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None);

        bool Replayed(ServiceBusMessage m) => m.ApplicationProperties.TryGetValue("ReplayRequestId", out var id) && Equals(id, command.RequestId.ToString());
        await WaitUntil(() => Task.FromResult(sender.Delivered.Count(Replayed) == 4));
        Assert.Equal(4, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(1, await Scalar($"SELECT count(*)::int FROM agent.replay_request WHERE request_id = '{command.RequestId}' " +
            "AND state = 'Completed' AND read = 4 AND published = 4 AND new_in_agent_store = 2 AND checkpoint_time IS NOT NULL"));
    }

    private sealed class ListSource(IReadOnlyList<Passing> passings) : VeloTime.Agent.Replay.IPassingReplaySource
    {
        public bool ReadsInTimeOrder => true;
        public PassingReplayCapability? Describe() => new(VeloTime.Agent.Interface.PassingReplayModes.Source, null, null, true);
        public async IAsyncEnumerable<VeloTime.Agent.Replay.PassingReplayItem> ReadAsync(VeloTime.Agent.Replay.PassingReplayRange range,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var passing in passings) yield return passing;
            await Task.CompletedTask;
        }
        public event EventHandler? CapabilityChanged { add { } remove { } }
    }

    [PostgreSqlOutboxFact]
    public async Task HostRemainsRunningAndAcceptsAnotherBatchAfterRepeatedBrokerFailures()
    {
        var host = await StartHost(new TestSender());
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
        await service.SendEventsAsync([Loop("first")]);
        await WaitUntil(async () => await Scalar("SELECT COALESCE(max(delivery_attempt), 0)::int FROM agent.smb_outbox") >= 4);

        Assert.False(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
        await service.SendEventsAsync([Loop("second")]);

        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE NOT delivery_complete AND NOT delivery_aborted"));
        Assert.False(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
    }

    [PostgreSqlOutboxFact]
    public async Task CleanupDeletesOldDeliveredMessagesAndKeepsAbortedAndRecentOnes()
    {
        // Only the interval is shortened; age and batch size are the production values.
        await StartHost(new TestSender(), configure: settings => settings.MessageCleanup.Interval = TimeSpan.FromSeconds(1));
        await Execute(connectionString, """
            INSERT INTO agent.smb_outbox (id, timestamp, bus_name, message_type, message_payload, path,
                delivery_attempt, delivery_complete, delivery_aborted, lock_expires_on)
            SELECT gen_random_uuid(), now() - interval '2 hours', 'old', 'x', '\x00'::bytea, 'x', 1, true, false, now()
            FROM generate_series(1, 2500);
            INSERT INTO agent.smb_outbox (id, timestamp, bus_name, message_type, message_payload, path,
                delivery_attempt, delivery_complete, delivery_aborted, lock_expires_on)
            VALUES (gen_random_uuid(), now() - interval '10 minutes', 'recent', 'x', '\x00'::bytea, 'x', 1, true, false, now()),
                   (gen_random_uuid(), now() - interval '2 hours', 'aborted', 'x', '\x00'::bytea, 'x', 1, true, true, now());
            """);
        // 2,500 rows are more than two batches of 1,000.
        await WaitUntil(async () => await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE bus_name = 'old'") == 0);
        Assert.Equal(1, await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE bus_name = 'recent'"));
        Assert.Equal(1, await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE bus_name = 'aborted'"));
    }

    [PostgreSqlOutboxFact]
    public async Task OldestFailureBlocksLaterEventsAndRecoversAfterRestart()
    {
        var sender = new TestSender { Available = true, RejectedLoop = "first" };
        var host = await StartHost(sender);
        var settings = host.Services.GetRequiredService<PostgreSqlOutboxSettings>();
        Assert.True(settings.MaintainSequence);
        Assert.Equal(100, settings.PollBatchSize);
        Assert.Equal(int.MaxValue, settings.MaxDeliveryAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(50), settings.PollIdleSleep);
        Assert.True(settings.MessageCleanup.Enabled);
        Assert.Equal(TimeSpan.FromHours(1), settings.MessageCleanup.Age);
        Assert.Equal(TimeSpan.FromMinutes(10), settings.MessageCleanup.Interval);
        Assert.Equal(1000, settings.MessageCleanup.BatchSize);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
            var repository = Assert.IsType<DbContextOutboxRepository<AgentDbContext>>(
                scope.ServiceProvider.GetRequiredService<IPostgreSqlMessageOutboxRepository>());
            Assert.Same(storage, repository.DbContext);
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync([Loop("first"), Loop("second")]);
        }
        await WaitUntil(async () => await Scalar("SELECT max(delivery_attempt) FROM agent.smb_outbox") >= 5);
        Assert.Empty(sender.Delivered);
        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE NOT delivery_complete AND NOT delivery_aborted"));
        await WaitUntil(() => Task.FromResult(logs.Errors.Any(m => m.Contains("Error while processing Path:", StringComparison.Ordinal))));
        Assert.Contains(logs.Errors, m => m.Contains("Producing message batch", StringComparison.Ordinal));
        Assert.False(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
        await host.StopAsync();
        sender.RejectedLoop = null;
        await StartHost(sender);
        await WaitUntil(async () => await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE delivery_complete") == 2);
        Assert.Equal(new[] { "first", "second" }, sender.Delivered.Select(m => JsonSerializer.Deserialize<LoopConfigEvent>(m.Body, JsonOptions)!.LoopId));
        Assert.All(sender.Delivered, m =>
        {
            Assert.Equal("test-agent", m.ApplicationProperties["AgentId"]);
            Assert.Equal(nameof(LoopConfigEvent), m.ApplicationProperties["MessageName"]);
            Assert.Equal("test-agent", m.SessionId);
        });
    }

    [PostgreSqlOutboxFact]
    public async Task PassingResendsDedupeEveryCallAndNeverOverwritePersistedRows()
    {
        var host = await StartHost(new TestSender());
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
        await service.SendEventsAsync([Passing("one"), Passing("one")]);
        await service.SendEventsAsync([Passing("one", true), Passing("two"), Passing("two")]);
        await service.SendEventsAsync([Passing("one", true), Passing("two", true)]);
        await service.SendEventsAsync([Passing("three")]);
        await service.SendEventsAsync([Passing("three", true)]);
        Assert.Equal(3, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.passing WHERE low_battery"));
        Assert.Equal(3, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
    }

    [PostgreSqlOutboxFact]
    public async Task HardwarePassingIdIsStoredOptionalAndNeverOverwrittenByResends()
    {
        var host = await StartHost(new TestSender());
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
        await service.SendEventsAsync([Passing("one", hardwarePassingId: "4711"), Passing("two")]);
        await service.SendEventsAsync([Passing("one", hardwarePassingId: "9999"), Passing("two", hardwarePassingId: "42")]);
        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(1, await Scalar($"SELECT count(*)::int FROM agent.passing WHERE id = '{PassingId("one")}' AND hardware_passing_id = '4711'"));
        Assert.Equal(1, await Scalar($"SELECT count(*)::int FROM agent.passing WHERE id = '{PassingId("two")}' AND hardware_passing_id IS NULL"));
        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
    }

    [PostgreSqlOutboxFact]
    public async Task PassingStrengthAndHitsAreStoredOptionalAndSent()
    {
        var host = await StartHost(new TestSender());
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
        var measured = Passing("measured");
        await service.SendEventsAsync([new Passing
        {
            Id = measured.Id, Time = measured.Time, TransponderType = measured.TransponderType, TransponderId = measured.TransponderId,
            LoopId = measured.LoopId, Strength = 87.5, Hits = 31
        }, Passing("unmeasured")]);
        Assert.Equal(1, await Scalar($"SELECT count(*)::int FROM agent.passing WHERE id = '{PassingId("measured")}' AND strength = 87.5 AND hits = 31"));
        Assert.Equal(1, await Scalar($"SELECT count(*)::int FROM agent.passing WHERE id = '{PassingId("unmeasured")}' AND strength IS NULL AND hits IS NULL"));
        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
    }

    [PostgreSqlOutboxFact]
    public async Task PassingInsertRejectsNonUtcDateTimeKinds()
    {
        var host = await StartHost(new TestSender());
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
        foreach (var kind in new[] { DateTimeKind.Local, DateTimeKind.Unspecified })
        {
            var passing = Passing($"non-utc-{kind}", time: DateTime.SpecifyKind(DateTime.UtcNow, kind));
            await Assert.ThrowsAnyAsync<Exception>(() => service.SendEventsAsync([passing]));
            Assert.Empty(scope.ServiceProvider.GetRequiredService<AgentDbContext>().ChangeTracker.Entries());
            Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.passing"));
            Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
        }
    }

    [PostgreSqlOutboxFact]
    public async Task ConcurrentPassingResendsInSeparateScopesAreDeduplicatedNotErrors()
    {
        var host = await StartHost(new TestSender());
        await using var firstScope = host.Services.CreateAsyncScope();
        await using var secondScope = host.Services.CreateAsyncScope();
        insertGate.Target = firstScope.ServiceProvider.GetRequiredService<AgentDbContext>();
        var first = Task.Run(() => firstScope.ServiceProvider.GetRequiredService<MessagingService>()
            .SendEventsAsync([KeyedPassing("shared"), KeyedPassing("first-only")]));
        // The first call has inserted "shared" and its outbox row but not committed; the second call must block on that row.
        await insertGate.Inserted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = Task.Run(() => secondScope.ServiceProvider.GetRequiredService<MessagingService>()
            .SendEventsAsync([KeyedPassing("second-only"), KeyedPassing("shared", true)]));
        await WaitUntil(async () => await Scalar(
            $"SELECT count(*)::int FROM pg_stat_activity WHERE datname = '{databaseName}' AND wait_event_type = 'Lock'") == 1);
        insertGate.Release();
        await Task.WhenAll(first, second);

        Assert.Equal(3, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.passing WHERE low_battery"));
        Assert.Equal(3, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
        foreach (var id in new[] { "shared", "first-only", "second-only" })
            Assert.Equal(1, await OutboxPassingCount(id));
    }

    [PostgreSqlOutboxFact]
    public async Task ConcurrentPassingResendInsertsWhenWinningTransactionRollsBack()
    {
        var host = await StartHost(new TestSender());
        await using var firstScope = host.Services.CreateAsyncScope();
        await using var secondScope = host.Services.CreateAsyncScope();
        insertGate.Target = firstScope.ServiceProvider.GetRequiredService<AgentDbContext>();
        insertGate.FailCommit = true;
        var first = Task.Run(() => firstScope.ServiceProvider.GetRequiredService<MessagingService>()
            .SendEventsAsync([KeyedPassing("shared"), KeyedPassing("first-only")]));
        await insertGate.Inserted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = Task.Run(() => secondScope.ServiceProvider.GetRequiredService<MessagingService>()
            .SendEventsAsync([KeyedPassing("shared", true), KeyedPassing("second-only")]));
        await WaitUntil(async () => await Scalar(
            $"SELECT count(*)::int FROM pg_stat_activity WHERE datname = '{databaseName}' AND wait_event_type = 'Lock'") == 1);
        insertGate.Release();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        await second;

        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(1, await Scalar($"SELECT count(*)::int FROM agent.passing WHERE id = '{PassingId("shared")}' AND low_battery"));
        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
        Assert.Equal(1, await OutboxPassingCount("shared"));
        Assert.Equal(1, await OutboxPassingCount("second-only"));
        Assert.Equal(0, await OutboxPassingCount("first-only"));
    }

    [PostgreSqlOutboxFact]
    public async Task LargeMultiChunkPassingBatchIsInsertedAndEnqueuedOncePerPassing()
    {
        var host = await StartHost(new TestSender());
        var ids = Enumerable.Range(0, 2500).Select(i => $"p{2500 - i:D5}").ToArray();
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync(ids.Select(id => KeyedPassing(id)));
        Assert.Equal(2500, await Scalar("SELECT count(*)::int FROM agent.passing"));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"SELECT {OutboxPassingId} FROM agent.smb_outbox", connection);
        var enqueued = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) enqueued.Add(reader.GetString(0));
        Assert.Equal(ids.Order(StringComparer.Ordinal), enqueued.Order(StringComparer.Ordinal));
    }

    // KeyedPassing labels each passing by its LoopId; its UUID passing ID is derived from the same label.
    private const string OutboxPassingId =
        "coalesce(convert_from(message_payload, 'UTF8')::jsonb->>'LoopId', convert_from(message_payload, 'UTF8')::jsonb->>'loopId')";

    /// <summary>Agents must use UUID passing IDs; tests keep readable labels and derive a stable UUID from each.</summary>
    private static Guid PassingId(string label) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(label)));

    private static Passing KeyedPassing(string id, bool lowBattery = false) => new()
    {
        Id = PassingId(id), Time = DateTime.UtcNow, TransponderType = "X2", TransponderId = "123", LoopId = id, LowBattery = lowBattery
    };

    private Task<int> OutboxPassingCount(string id) =>
        Scalar($"SELECT count(*)::int FROM agent.smb_outbox WHERE {OutboxPassingId} = '{id}'");

    [PostgreSqlOutboxFact]
    public async Task SerializationFailureMidBatchRollsBackOutboxAndClearsTracker()
    {
        var host = await StartHost(new TestSender());
        var options = new JsonSerializerOptions(JsonOptions);
        options.Converters.Add(new RejectSecondPassing());
        host.Services.GetRequiredService<JsonMessageSerializer>().Options = options;
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
        await Assert.ThrowsAnyAsync<Exception>(() => service.SendEventsAsync([Passing("one"), Passing("two")]));
        Assert.Empty(scope.ServiceProvider.GetRequiredService<AgentDbContext>().ChangeTracker.Entries());
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
        host.Services.GetRequiredService<JsonMessageSerializer>().Options = JsonOptions;
        await service.SendEventsAsync([Passing("one"), Passing("two")]);
        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
    }

    [PostgreSqlOutboxFact]
    public async Task PassingInsertFailureRollsBackPreviouslyInsertedOutboxEvents()
    {
        var host = await StartHost(new TestSender());
        await Execute(connectionString, $"ALTER TABLE agent.passing ADD CONSTRAINT reject_two CHECK (id <> '{PassingId("two")}')");
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
        await Assert.ThrowsAsync<DbUpdateException>(() => service.SendEventsAsync([Passing("one"), Passing("two")]));
        Assert.Empty(scope.ServiceProvider.GetRequiredService<AgentDbContext>().ChangeTracker.Entries());
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
    }

    [PostgreSqlOutboxFact]
    public async Task OutboxInsertFailureAndCancellationPropagateWithoutPersistingPassings()
    {
        var host = await StartHost(new TestSender());
        await Execute(connectionString, "ALTER TABLE agent.smb_outbox ADD CONSTRAINT reject_enqueue CHECK (false)");
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
        await Assert.ThrowsAnyAsync<Exception>(() => service.SendEventsAsync([Passing("one")]));
        Assert.Empty(scope.ServiceProvider.GetRequiredService<AgentDbContext>().ChangeTracker.Entries());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SendEventsAsync([Passing("one")], cancellation.Token));
        await service.SendEventsAsync(Array.Empty<Passing>(), cancellation.Token);
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
    }

    [PostgreSqlOutboxFact]
    public async Task CommitFailureRollsBackRowsAndOutboxAndAllowsRetryInSameScope()
    {
        var host = await StartHost(new TestSender());
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
        commitFailure.Enabled = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendEventsAsync([Passing("one")]));
        commitFailure.Enabled = false;
        Assert.Empty(scope.ServiceProvider.GetRequiredService<AgentDbContext>().ChangeTracker.Entries());
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(0, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
        await service.SendEventsAsync([Passing("one")]);
        Assert.Equal(1, await Scalar("SELECT count(*)::int FROM agent.passing"));
        Assert.Equal(1, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
    }

    [PostgreSqlOutboxFact]
    public async Task EveryEventContractIsDurableAndRetainsTransportCorrelation()
    {
        var sender = new TestSender();
        var host = await StartHost(sender);
        var enumerations = 0;
        IEnumerable<LoopConfig> Batch()
        {
            Assert.Equal(1, ++enumerations);
            yield return Loop("first");
            yield return Loop("second");
        }
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<MessagingService>();
            await service.SendEventsAsync(Batch());
            await service.SendEventAsync(new InstallationConfig { Systems = [] });
            await service.SendEventAsync(new LoopStatus { Time = DateTime.UtcNow, LoopId = "first", Noise = 0.1 });
            await service.SendEventsAsync([Passing("one")]);
            await service.SendEventsAsync([new SegmentConfig { SegmentId = "segment", Name = "Lap", FromLoopId = "first", ToLoopId = "second", Length = 250, SystemId = "system" }]);
            await service.SendEventsAsync([new SystemConfig { SystemId = "system", Sport = "cycling", Description = "system", Loops = [], Segments = [] }]);
        }
        Assert.Equal(7, await Scalar("SELECT count(*)::int FROM agent.smb_outbox"));
        Assert.Empty(sender.Delivered);
        sender.Available = true;
        await WaitUntil(async () => await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE delivery_complete") == 7);
        Assert.Equal(7, sender.Delivered.Count);
        Assert.Equal(6, sender.Delivered.Select(m => m.ApplicationProperties["MessageName"]).Distinct().Count());
        Assert.All(sender.Delivered, m =>
        {
            Assert.Equal("test-agent", m.ApplicationProperties["AgentId"]);
            Assert.Equal(m.ApplicationProperties["MessageName"].ToString() == nameof(PassingObservedV1) ? "X2_123" : "test-agent", m.SessionId);
        });
    }

    private sealed class CommitFailure : DbTransactionInterceptor
    {
        public bool Enabled { get; set; }
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Enabled) throw new InvalidOperationException("Simulated commit failure.");
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Holds one context's enqueue transaction open (inserted but uncommitted) until released.</summary>
    private sealed class PassingInsertGate : DbTransactionInterceptor
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public DbContext? Target { get; set; }
        public bool FailCommit { get; set; }
        public TaskCompletionSource Inserted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Release() => release.TrySetResult();
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Target == null || !ReferenceEquals(eventData.Context, Target)) return result;
            Inserted.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            if (FailCommit) throw new InvalidOperationException("Simulated commit failure.");
            return result;
        }
    }

    private sealed class TestLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Errors { get; } = new();
        public ILogger CreateLogger(string categoryName) => new TestLogger(Errors);
        public void Dispose() { }
        private sealed class TestLogger(ConcurrentQueue<string> errors) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel)) errors.Enqueue(formatter(state, exception));
            }
        }
    }

    [PostgreSqlOutboxFact]
    public async Task UnresolvableOldestEventRemainsPendingRatherThanBeingAborted()
    {
        var sender = new TestSender();
        var host = await StartHost(sender);
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync([Loop("first"), Loop("second")]);
        await Execute(connectionString, "UPDATE agent.smb_outbox SET message_type = $$Missing.Message, Missing.Assembly$$ WHERE id = (SELECT id FROM agent.smb_outbox ORDER BY timestamp LIMIT 1)");
        await WaitUntil(() => Task.FromResult(logs.Errors.Any(m => m.Contains("Error while processing outbox messages", StringComparison.Ordinal))));
        sender.Available = true;
        await Task.Delay(200);
        Assert.Empty(sender.Delivered);
        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE NOT delivery_complete AND NOT delivery_aborted"));
        Assert.False(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
    }

    [PostgreSqlOutboxFact]
    public async Task BacklogIsSentInOrderedBatchesAndCountedInMetrics()
    {
        var sender = new TestSender();
        var host = await StartHost(sender);
        using var meters = new AgentMeterReader(host);
        var loops = Enumerable.Range(0, 150).Select(i => Loop($"loop-{i:D3}")).ToArray();
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync(loops);
        await host.Services.GetServices<IHostedService>().OfType<VeloTime.Agent.Messaging.OutboxMonitor>().Single().SampleAsync(CancellationToken.None);
        Assert.Equal(150, meters.Gauge("velotime.messaging.outbox.pending"));
        Assert.True(meters.Gauge("velotime.messaging.outbox.oldest_age") >= 0);

        sender.Available = true;
        await WaitUntil(async () => await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE delivery_complete") == 150);
        // The sent counter is recorded after the batch is marked delivered, so wait for it too.
        await WaitUntil(() => Task.FromResult(meters.Sum("velotime.messaging.outbox.sent") >= 150));

        Assert.Equal(loops.Select(l => l.LoopId), sender.Delivered.Select(m => JsonSerializer.Deserialize<LoopConfigEvent>(m.Body, JsonOptions)!.LoopId));
        // 150 messages in polls of at most 100; failed attempts while unavailable add a few more calls, never one per message.
        Assert.True(sender.SendCalls < 75, $"Expected batched sends, saw {sender.SendCalls} send calls.");
        Assert.Equal(150, meters.Sum("velotime.messaging.outbox.enqueued"));
        Assert.Equal(150, meters.Sum("velotime.messaging.outbox.sent"));
        Assert.Contains(meters.Tags("velotime.messaging.outbox.enqueued"), t => t["message_type"] == nameof(LoopConfigEvent) && t["outbox"] == "agent");
        await host.Services.GetServices<IHostedService>().OfType<VeloTime.Agent.Messaging.OutboxMonitor>().Single().SampleAsync(CancellationToken.None);
        Assert.Equal(0, meters.Gauge("velotime.messaging.outbox.pending"));
        Assert.Equal(0, meters.Gauge("velotime.messaging.outbox.oldest_age"));
    }

    [PostgreSqlOutboxFact]
    public async Task FailedBatchInsideAPollKeepsLaterMessagesPendingInOrder()
    {
        // Two messages per Service Bus batch, so the poll of six is sent as [a b] [c d] [e f]; [c d] is rejected.
        var sender = new TestSender { Available = true, RejectedLoop = "c", MaxPerBatch = 2 };
        var host = await StartHost(sender);
        using var meters = new AgentMeterReader(host);
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MessagingService>().SendEventsAsync(
                new[] { "a", "b", "c", "d", "e", "f" }.Select(Loop));
        await WaitUntil(async () => await Scalar($"SELECT delivery_attempt FROM agent.smb_outbox WHERE coalesce(convert_from(message_payload, 'UTF8')::jsonb->>'LoopId', convert_from(message_payload, 'UTF8')::jsonb->>'loopId') = 'c'") >= 3);

        Assert.Equal(new[] { "a", "b" }, sender.Delivered.Select(m => JsonSerializer.Deserialize<LoopConfigEvent>(m.Body, JsonOptions)!.LoopId));
        Assert.Equal(4, await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE NOT delivery_complete AND NOT delivery_aborted"));
        Assert.True(meters.Sum("velotime.messaging.outbox.send_failures") >= 8, "Each failed poll counts its four undelivered messages.");

        sender.RejectedLoop = null;
        await WaitUntil(async () => await Scalar("SELECT count(*)::int FROM agent.smb_outbox WHERE delivery_complete") == 6);
        Assert.Equal(new[] { "a", "b", "c", "d", "e", "f" },
            sender.Delivered.Select(m => JsonSerializer.Deserialize<LoopConfigEvent>(m.Body, JsonOptions)!.LoopId));
    }

    [Fact]
    public void OutboxPollBatchSizeIsConfigurableAndBoundedByOneServiceBusBatch()
    {
        Assert.Equal(1, BuildPollSettings("1").PollBatchSize);
        Assert.Equal(100, BuildPollSettings(null).PollBatchSize);
        Assert.Throws<ArgumentOutOfRangeException>(() => BuildPollSettings("101"));
        Assert.Throws<ArgumentOutOfRangeException>(() => BuildPollSettings("0"));
    }

    private static PostgreSqlOutboxSettings BuildPollSettings(string? batchSize)
    {
        var builder = Host.CreateApplicationBuilder();
        var settings = new Dictionary<string, string?>
        {
            ["VELOTIME_AGENT"] = "test-agent",
            ["ConnectionStrings:AgentDb"] = "Host=localhost;Database=unused",
            ["ConnectionStrings:MessageBus"] = "Endpoint=sb://localhost/;SharedAccessKeyName=test;SharedAccessKey=dGVzdA=="
        };
        if (batchSize is not null) settings["MessageBus:OutboxPollBatchSize"] = batchSize;
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddSingleton<IControlService, TestControl>();
        builder.ConfigureAgent();
        using var host = builder.Build(); // Not started: no database or bus.
        return host.Services.GetRequiredService<PostgreSqlOutboxSettings>();
    }

    /// <summary>Reads the VeloTime.Agent meter of one host only (meters are scoped to the host's meter factory).</summary>
    private sealed class AgentMeterReader : IDisposable
    {
        private readonly System.Diagnostics.Metrics.MeterListener listener = new();
        private readonly ConcurrentQueue<(string Name, double Value, Dictionary<string, string?> Tags)> measurements = new();

        public AgentMeterReader(IHost host)
        {
            var factory = host.Services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "VeloTime.Agent" && ReferenceEquals(instrument.Meter.Scope, factory)) l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((i, v, t, _) => Add(i.Name, v, t));
            listener.SetMeasurementEventCallback<int>((i, v, t, _) => Add(i.Name, v, t));
            listener.SetMeasurementEventCallback<double>((i, v, t, _) => Add(i.Name, v, t));
            listener.Start();
        }

        public double Sum(string name) => measurements.Where(m => m.Name == name).Sum(m => m.Value);

        public IEnumerable<Dictionary<string, string?>> Tags(string name) => measurements.Where(m => m.Name == name).Select(m => m.Tags);

        public double Gauge(string name)
        {
            var before = measurements.Count;
            listener.RecordObservableInstruments();
            return measurements.Skip(before).Last(m => m.Name == name).Value;
        }

        private void Add(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var copy = new Dictionary<string, string?>();
            foreach (var tag in tags) copy[tag.Key] = tag.Value?.ToString();
            measurements.Enqueue((name, value, copy));
        }

        public void Dispose() => listener.Dispose();
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static Passing Passing(string id, bool lowBattery = false, DateTime? time = null, string? hardwarePassingId = null) => new()
    {
        Id = PassingId(id), Time = time ?? DateTime.UtcNow, TransponderType = "X2", TransponderId = "123", LoopId = "loop", LowBattery = lowBattery,
        HardwarePassingId = hardwarePassingId
    };

    private static async Task WaitUntil(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!await condition()) await Task.Delay(50, timeout.Token);
    }

    private sealed class RejectSecondPassing : JsonConverter<PassingObservedV1>
    {
        public override PassingObservedV1? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, PassingObservedV1 value, JsonSerializerOptions options)
        {
            if (++count == 2) throw new JsonException("Simulated serialization failure.");
            JsonSerializer.Serialize(writer, value, JsonOptions);
        }
        private int count;
    }

    private static LoopConfig Loop(string id) => new() { LoopId = id, Name = id, SystemId = "system", Order = 1 };

    private async Task<IHost> StartHost(TestSender sender, bool reportCapabilities = false,
        VeloTime.Agent.Replay.IPassingReplaySource? replaySource = null, Action<PostgreSqlOutboxSettings>? configure = null,
        bool enrolled = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(logs);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["VELOTIME_AGENT"] = "test-agent",
            ["ConnectionStrings:AgentDb"] = connectionString,
            ["ConnectionStrings:MessageBus"] = "Endpoint=sb://localhost/;SharedAccessKeyName=test;SharedAccessKey=dGVzdA==",
            ["MessageBus:OutboxPollIdleSleep"] = "00:00:00.05",
            // Off by default so the startup capability report does not count as one of the tested events.
            ["Agent:ReportCapabilities"] = reportCapabilities ? "true" : "false",
            ["Agent:Replay:ChunkSize"] = "2",
            ["Agent:Replay:ChunkPause"] = "00:00:00.01"
        });
        builder.Services.AddSingleton<IControlService, TestControl>();
        if (enrolled)
        {
            builder.Configuration["Agent:ApiUrl"] = "http://timing.invalid/";
            builder.Configuration["Agent:AgentId"] = "test-agent";
            builder.ConfigureAgent(null, (_, _) => AgentEnrollmentTests.Identity("test-agent"));
            builder.Services.AddSingleton<VeloTime.Agent.Enrollment.AgentEnrollmentClient>(new AgentEnrollmentTests.FakeEnrollmentClient());
        }
        else builder.ConfigureAgent();
        if (replaySource is not null) builder.Services.AddSingleton(replaySource);
        builder.Services.ConfigureDbContext<AgentDbContext>(options => options.AddInterceptors(commitFailure, insertGate), ServiceLifetime.Singleton);
        var host = builder.Build();
        hosts.Add(host);
        var target = ((IMessageBusTarget)host.Services.GetRequiredService<IMessageBus>()).Target;
        var bus = enrolled
            ? Assert.IsType<ServiceBusMessageBus>(((ICompositeMessageBus)target).GetChildBus("agent-send"))
            : Assert.IsType<ServiceBusMessageBus>(target);
        bus.ProviderSettings.SenderFactory = (_, _) => sender;
        configure?.Invoke(host.Services.GetRequiredService<PostgreSqlOutboxSettings>());
        await host.StartAsync();
        await bus.Start();
        await WaitUntil(async () => await Scalar("SELECT (to_regclass($$agent.smb_outbox$$) IS NOT NULL)::int") == 1);
        return host;
    }

    private async Task<int> Scalar(string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestControl : IControlService
    {
        public Task PauseAgent() => Task.CompletedTask;
        public Task ResumeAgent() => Task.CompletedTask;
    }

    private sealed class TestSender : ServiceBusSender
    {
        private readonly ConcurrentDictionary<ServiceBusMessageBatch, List<ServiceBusMessage>> batches = new();
        public bool Available { get; set; }
        public string? RejectedLoop { get; set; }
        /// <summary>Simulates the Service Bus batch size limit; the bulk producer then splits a poll into several sends.</summary>
        public int MaxPerBatch { get; set; } = int.MaxValue;
        private int sendCalls;
        public int SendCalls => Volatile.Read(ref sendCalls);
        public ConcurrentQueue<ServiceBusMessage> Delivered { get; } = new();
        public override ValueTask<ServiceBusMessageBatch> CreateMessageBatchAsync(CancellationToken cancellationToken = default)
        {
            var messages = new List<ServiceBusMessage>();
            var batch = ServiceBusModelFactory.ServiceBusMessageBatch(0, messages, tryAddCallback: _ => messages.Count < MaxPerBatch);
            batches[batch] = messages;
            return ValueTask.FromResult(batch);
        }
        public override async Task SendMessagesAsync(ServiceBusMessageBatch messageBatch, CancellationToken cancellationToken = default)
        {
            var messages = batches[messageBatch];
            batches.TryRemove(messageBatch, out _);
            Interlocked.Increment(ref sendCalls);
            await Task.Delay(100, cancellationToken);
            if (!Available || messages.Any(m => RejectedLoop != null && JsonSerializer.Deserialize<LoopConfigEvent>(m.Body, JsonOptions)?.LoopId == RejectedLoop)) throw new ServiceBusException("Simulated outage.", ServiceBusFailureReason.ServiceCommunicationProblem);
            foreach (var message in messages) Delivered.Enqueue(message);
        }
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public override Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

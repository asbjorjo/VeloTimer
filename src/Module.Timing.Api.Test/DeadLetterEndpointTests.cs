using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>Dead-letter review against an in-memory broker (docs/guides/administration.md "Dead-lettered messages").</summary>
public sealed class DeadLetterEndpointTests(TimingApiFactory factory) : IClassFixture<TimingApiFactory>
{
    private const string Queue = "/api/timing/dead-letters/velotime-agent/timing";

    [Fact]
    public async Task Queues_CoverEveryDeclaredSubscription_AndAMissingOneCountsAsEmpty()
    {
        var broker = new FakeBroker { Missing = "velotime-statistics/export" };
        broker.Add("velotime-agent/timing", 3);
        broker.Add("velotime-timing/statistics", DeadLetterService.CountLimit + 5);
        using var client = Client(broker);

        var queues = await client.GetFromJsonAsync<List<DeadLetterQueueDTO>>("/api/timing/dead-letters");

        Assert.Equal(DeadLetterService.Subscriptions.Select(s => (s.Topic, s.Subscription)), queues!.Select(q => (q.Topic, q.Subscription)));
        var timing = queues!.Single(q => q is { Topic: "velotime-agent", Subscription: "timing" });
        Assert.Equal((3, false, FakeBroker.Start.AddSeconds(1)), (timing.Count, timing.CountCapped, timing.OldestEnqueuedAtUtc!.Value));
        var statistics = queues!.Single(q => q is { Topic: "velotime-timing", Subscription: "statistics" });
        Assert.Equal((DeadLetterService.CountLimit, true), (statistics.Count, statistics.CountCapped));
        Assert.Equal(6, queues!.Count(q => q.Count == 0 && q.OldestEnqueuedAtUtc is null));
        Assert.Equal(0, broker.Received);
    }

    /// <summary>Azure answers a peek of a subscription that does not exist with a timeout; only a receive says "not found".</summary>
    [Fact]
    public async Task SubscriptionsMissingInAzure_CountAsEmpty_AndDoNotHideTheOthers()
    {
        var broker = new FakeBroker { MissingInAzure = ["velotime-agent/timing-replay", "velotime-timing/statistics-replay"] };
        broker.Add("velotime-agent/timing", 3);
        using var client = Client(broker);

        var queues = await client.GetFromJsonAsync<List<DeadLetterQueueDTO>>("/api/timing/dead-letters");
        var page = await client.GetFromJsonAsync<DeadLetterPage>("/api/timing/dead-letters/velotime-agent/timing-replay");

        Assert.Equal(3, queues!.Single(q => q is { Topic: "velotime-agent", Subscription: "timing" }).Count);
        Assert.All(queues!, queue => Assert.False(queue.Unavailable));
        Assert.Empty(page!.Messages);
        Assert.Equal(0, broker.Received);
    }

    [Fact]
    public async Task AQueueThatCannotBeRead_IsMarked_AndTheOthersAreListed()
    {
        var broker = new FakeBroker { TimesOut = "velotime-timing/statistics" };
        broker.Add("velotime-agent/timing", 3);
        broker.Add("velotime-timing/statistics", 2);
        using var client = Client(broker);

        var queues = await client.GetFromJsonAsync<List<DeadLetterQueueDTO>>("/api/timing/dead-letters");

        Assert.Equal("statistics", Assert.Single(queues!, queue => queue.Unavailable).Subscription);
        Assert.Equal(3, queues!.Single(q => q is { Topic: "velotime-agent", Subscription: "timing" }).Count);
        // The message received to see whether the queue exists is given back.
        Assert.Equal([1L], broker.Abandoned);
    }

    [Fact]
    public void Subscriptions_MatchTheTopology()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "VeloTimer.sln"))) directory = directory.Parent;
        using var topology = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "src/MessageBus.Topology/topology.json")));
        var declared = topology.RootElement.GetProperty("MessageBusTopology").GetProperty("Topics").EnumerateArray()
            .SelectMany(topic => topic.GetProperty("subscriptions").EnumerateArray()
                .Select(subscription => $"{topic.GetProperty("name").GetString()}/{subscription.GetProperty("name").GetString()}"));

        Assert.Equal(declared.Order(), DeadLetterService.Subscriptions.Select(s => $"{s.Topic}/{s.Subscription}").Order());
    }

    [Fact]
    public async Task Page_ListsOldestFirst_AndContinuesFromTheNextSequenceNumber()
    {
        var broker = new FakeBroker();
        broker.Add("velotime-agent/timing", 5);
        using var client = Client(broker);

        var first = await client.GetFromJsonAsync<DeadLetterPage>($"{Queue}?take=3");
        Assert.Equal([1, 2, 3], first!.Messages.Select(m => m.SequenceNumber));
        Assert.Equal(4, first.NextSequenceNumber);
        Assert.Equal(new DeadLetterDTO(1, "id-1", "PassingObservedV1", "session-1", "x2-test", FakeBroker.Start.AddSeconds(1),
            "MaxDeliveryCountExceeded", "Failed ten times", 10), first.Messages[0]);

        var second = await client.GetFromJsonAsync<DeadLetterPage>($"{Queue}?from=4&take=3");
        Assert.Equal([4, 5], second!.Messages.Select(m => m.SequenceNumber));
        Assert.Null(second.NextSequenceNumber);
    }

    [Fact]
    public async Task Detail_ShowsBodyAndPropertiesWithoutTheDeadLetterReason()
    {
        var broker = new FakeBroker();
        broker.Add("velotime-agent/timing", 1);
        broker.Queues["velotime-agent/timing"].Add(FakeBroker.Message(2, new BinaryData(new byte[] { 0xff, 0xfe })));
        using var client = Client(broker);

        var detail = await client.GetFromJsonAsync<DeadLetterDetailDTO>($"{Queue}/1");
        Assert.Equal(("{\"n\":1}", false), (detail!.Body, detail.BodyIsBase64));
        Assert.Equal(["AgentId", "MessageName"], detail.Properties.Keys.Order());

        var binary = await client.GetFromJsonAsync<DeadLetterDetailDTO>($"{Queue}/2");
        Assert.Equal(("//4=", true), (binary!.Body, binary.BodyIsBase64));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Queue}/3")).StatusCode);
    }

    [Fact]
    public async Task Resubmit_SendsTheSameMessageAgain_RemovesIt_AndGivesTheOthersBack()
    {
        var broker = new FakeBroker();
        broker.Add("velotime-agent/timing", 4);
        using var client = Client(broker);

        var result = await Act(client, "resubmit", 2, 4, 99);

        Assert.Equal(2, result.Completed);
        Assert.Equal([99], result.Remaining);
        Assert.Equal([1, 3], broker.Queues["velotime-agent/timing"].Select(m => m.SequenceNumber));
        Assert.Equal([1, 3], broker.Abandoned.Order());
        Assert.All(broker.Sent, sent => Assert.Equal("velotime-agent", sent.Topic));
        var message = broker.Sent.Select(sent => sent.Message).Single(m => m.MessageId == "id-2");
        Assert.Equal(("session-2", "{\"n\":2}", "application/json"), (message.SessionId, message.Body.ToString(), message.ContentType));
        Assert.Equal(["AgentId", "MessageName"], message.ApplicationProperties.Keys.Order());
    }

    [Fact]
    public async Task Delete_RemovesTheMessagesWithoutSendingThem()
    {
        var broker = new FakeBroker();
        broker.Add("velotime-agent/timing", 3);
        using var client = Client(broker);

        var result = await Act(client, "delete", 1, 2);

        Assert.Equal(2, result.Completed);
        Assert.Empty(result.Remaining);
        Assert.Empty(broker.Sent);
        Assert.Equal([3], broker.Queues["velotime-agent/timing"].Select(m => m.SequenceNumber));
    }

    [Fact]
    public async Task Resubmit_KeepsAMessageThatCouldNotBeSent()
    {
        var broker = new FakeBroker { RefusedMessageId = "id-1" };
        broker.Add("velotime-agent/timing", 2);
        using var client = Client(broker);

        var result = await Act(client, "resubmit", 1, 2);

        Assert.Equal(1, result.Completed);
        Assert.Equal([1], result.Remaining);
        Assert.Equal([1], broker.Queues["velotime-agent/timing"].Select(m => m.SequenceNumber));
        Assert.Equal([1], broker.Abandoned);
    }

    [Fact]
    public async Task Act_ReportsWhatWasDone_WhenTheBrokerFailsHalfway()
    {
        var broker = new FakeBroker { FailReceiveAfter = 1 };
        broker.Add("velotime-agent/timing", 150);
        using var client = Client(broker);

        var result = await Act(client, "delete", 1, 150);

        Assert.Equal(1, result.Completed);
        Assert.Equal([150], result.Remaining);
        Assert.Equal(99, broker.Abandoned.Count);
    }

    [Fact]
    public async Task Act_ReadsALimitedPartOfTheQueue()
    {
        var broker = new FakeBroker();
        broker.Add("velotime-agent/timing", DeadLetterService.SearchLimit + 50);
        using var client = Client(broker);

        var result = await Act(client, "delete", DeadLetterService.SearchLimit + 10);

        Assert.Equal(0, result.Completed);
        Assert.Equal([DeadLetterService.SearchLimit + 10], result.Remaining);
        Assert.Equal(DeadLetterService.SearchLimit, broker.Received);
        Assert.Equal(DeadLetterService.SearchLimit, broker.Abandoned.Count);
    }

    [Fact]
    public async Task Act_AnswersInTime_WhenTheBrokerStalls()
    {
        var clock = new ManualClock();
        var broker = new FakeBroker { StallAfterReceive = true };
        broker.Add("velotime-agent/timing", 100);
        var service = new DeadLetterService(broker, NullLogger<DeadLetterService>.Instance, clock);

        // 7 s to act and 1.5 s to give back, however many messages are left. The clock stands still in between, so a slow
        // machine takes none of that time, and a call that waits for more never answers.
        var acting = service.ResubmitAsync(DeadLetterService.Subscriptions[0], [.. Enumerable.Range(1, 100).Select(n => (long)n)], null, default);
        await broker.SendStalled.Task.WaitAsync(Patience);
        clock.Advance(TimeSpan.FromSeconds(7));
        await broker.AbandonStalled.Task.WaitAsync(Patience);
        Assert.False(acting.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1.5));
        var result = await acting.WaitAsync(Patience);

        Assert.Equal((0, 100), (result.Completed, result.Remaining.Count));
        Assert.Empty(broker.Sent);
    }

    [Fact]
    public async Task Resubmit_KeepsTheMessages_WhenTheAzureSignInFails()
    {
        var broker = new FakeBroker { SendFailure = new CredentialUnavailableException("no token") };
        broker.Add("velotime-agent/timing", 2);
        using var client = Client(broker);

        var result = await Act(client, "resubmit", 1, 2);

        Assert.Equal((0, 2), (result.Completed, result.Remaining.Count));
        Assert.Equal([1, 2], broker.Abandoned.Order());
    }

    [Fact]
    public async Task InvalidRequestsAreRefused()
    {
        var broker = new FakeBroker();
        using var client = Client(broker);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/timing/dead-letters/velotime-agent-control/x2-test")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(client, "/api/timing/dead-letters/other/timing/delete", 1)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Queue}?take=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Queue}?take={DeadLetterService.MaxPageSize + 1}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Queue}?from=-1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, $"{Queue}/resubmit")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Post(client, $"{Queue}/resubmit", [.. Enumerable.Range(1, DeadLetterActionRequest.MaxMessages + 1).Select(n => (long)n)])).StatusCode);
    }

    [Fact]
    public async Task UnavailableServiceBus_IsExplained()
    {
        using var refused = Client(new FakeBroker { PeekFailure = new UnauthorizedAccessException() });
        await AssertUnavailable(await refused.GetAsync("/api/timing/dead-letters"), "Data Receiver");
        using var busy = Client(new FakeBroker { PeekFailure = new ServiceBusException("busy", ServiceBusFailureReason.ServiceBusy) });
        await AssertUnavailable(await busy.GetAsync(Queue), "Try again shortly");
        await AssertUnavailable(await busy.GetAsync("/api/timing/dead-letters"), "Try again shortly");
        using var signIn = Client(new FakeBroker { PeekFailure = new CredentialUnavailableException("no token") });
        await AssertUnavailable(await signIn.GetAsync("/api/timing/dead-letters"), "could not sign in to Azure");
        using var none = Client(null);
        await AssertUnavailable(await none.GetAsync(Queue), "not configured");

        static async Task AssertUnavailable(HttpResponseMessage response, string reason)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains(reason, (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);
        }
    }

    [Theory]
    [InlineData("user")]
    [InlineData("timing-admin")]
    [InlineData("statistics-admin")]
    public async Task OnlyPlatformAdministratorsMayReviewDeadLetters(string role)
    {
        var broker = new FakeBroker();
        broker.Add("velotime-agent/timing", 1);
        using var client = Client(broker, role);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/timing/dead-letters")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Queue)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Queue}/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(client, $"{Queue}/resubmit", 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(client, $"{Queue}/delete", 1)).StatusCode);
        Assert.Single(broker.Queues["velotime-agent/timing"]);
    }

    private HttpClient Client(FakeBroker? broker, string role = "velotime-admin")
    {
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DeadLetterService>();
            services.AddSingleton(new DeadLetterService(broker, NullLogger<DeadLetterService>.Instance, TimeProvider.System));
        })).CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, string path, params long[] numbers) =>
        client.PostAsJsonAsync(path, new DeadLetterActionRequest(numbers));

    private static async Task<DeadLetterActionResult> Act(HttpClient client, string action, params long[] numbers)
    {
        var response = await Post(client, $"{Queue}/{action}", numbers);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DeadLetterActionResult>())!;
    }

    /// <summary>Real time for something that happens at once, unless it never does.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>A clock that only moves when told to.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly Lock gate = new();
        private readonly List<ManualTimer> timers = [];
        private TimeSpan elapsed;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (gate) return elapsed.Ticks; }

        /// <summary>One-shot timers only, which is what a cancellation token's time limit needs.</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            List<ManualTimer> due;
            lock (gate)
            {
                elapsed += by;
                due = [.. timers.Where(timer => timer.Due <= elapsed).OrderBy(timer => timer.Due)];
                timers.RemoveAll(due.Contains);
            }
            foreach (var timer in due) timer.Fire();
        }

        private sealed class ManualTimer(ManualClock clock, Action fire) : ITimer
        {
            public TimeSpan Due { get; private set; }
            public void Fire() => fire();

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock.gate)
                {
                    clock.timers.Remove(this);
                    if (dueTime == Timeout.InfiniteTimeSpan) return true;
                    Due = clock.elapsed + dueTime;
                    clock.timers.Add(this);
                }
                return true;
            }

            public void Dispose() { lock (clock.gate) clock.timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    /// <summary>Dead-letter queues in memory. A received message stays hidden from the same receiver, as a locked one does.</summary>
    private sealed class FakeBroker : ServiceBusClient
    {
        public static readonly DateTimeOffset Start = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        private readonly Lock gate = new();
        public Dictionary<string, List<ServiceBusReceivedMessage>> Queues { get; } = [];
        public List<(string Topic, ServiceBusMessage Message)> Sent { get; } = [];
        public List<long> Abandoned { get; } = [];
        public int Received { get; private set; }
        public string? Missing { get; init; }
        public string[] MissingInAzure { get; init; } = [];
        public string? TimesOut { get; init; }
        public string? RefusedMessageId { get; init; }
        public int FailReceiveAfter { get; init; } = int.MaxValue;
        public Exception? PeekFailure { get; init; }
        public Exception? SendFailure { get; init; }
        /// <summary>Sends and settlements hang until they are cancelled, as when the broker throttles.</summary>
        public bool StallAfterReceive { get; init; }
        public TaskCompletionSource SendStalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AbandonStalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task Stall(CancellationToken cancellationToken, TaskCompletionSource? stalled = null)
        {
            if (!StallAfterReceive) return Task.CompletedTask;
            stalled?.TrySetResult();
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public void Add(string queue, int count) => Queues[queue] = [.. Enumerable.Range(1, count).Select(n => Message(n, new BinaryData($"{{\"n\":{n}}}")))];

        public static ServiceBusReceivedMessage Message(int number, BinaryData body) => ServiceBusModelFactory.ServiceBusReceivedMessage(
            body, messageId: $"id-{number}", sessionId: $"session-{number}", contentType: "application/json", deliveryCount: 10,
            sequenceNumber: number, enqueuedTime: Start.AddSeconds(number), properties: new Dictionary<string, object>
            {
                ["MessageName"] = "PassingObservedV1", ["AgentId"] = "x2-test",
                ["DeadLetterReason"] = "MaxDeliveryCountExceeded", ["DeadLetterErrorDescription"] = "Failed ten times"
            });

        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options)
        {
            Assert.Equal((SubQueue.DeadLetter, ServiceBusReceiveMode.PeekLock), (options.SubQueue, options.ReceiveMode));
            return new Receiver(this, $"{topicName}/{subscriptionName}");
        }

        public override ServiceBusSender CreateSender(string queueOrTopicName) => new Sender(this, queueOrTopicName);
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class Receiver(FakeBroker broker, string queue) : ServiceBusReceiver
        {
            private readonly HashSet<long> locked = [];
            private int receives;
            private List<ServiceBusReceivedMessage> Messages => broker.Queues.GetValueOrDefault(queue) ?? [];

            public override Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekMessagesAsync(int maxMessages, long? fromSequenceNumber = null,
                CancellationToken cancellationToken = default)
            {
                if (broker.PeekFailure is { } failure) throw failure;
                if (broker.Missing == queue) throw new ServiceBusException("missing", ServiceBusFailureReason.MessagingEntityNotFound);
                if (broker.MissingInAzure.Contains(queue) || broker.TimesOut == queue)
                    throw new ServiceBusException("The operation is canceled because the owner is being closed.", ServiceBusFailureReason.ServiceTimeout);
                return Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>(
                    [.. Messages.Where(m => m.SequenceNumber >= (fromSequenceNumber ?? 0)).Take(maxMessages)]);
            }

            public override Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveMessagesAsync(int maxMessages, TimeSpan? maxWaitTime = null,
                CancellationToken cancellationToken = default)
            {
                if (broker.MissingInAzure.Contains(queue)) throw new ServiceBusException("missing", ServiceBusFailureReason.MessagingEntityNotFound);
                if (receives++ >= broker.FailReceiveAfter) throw new ServiceBusException("busy", ServiceBusFailureReason.ServiceBusy);
                List<ServiceBusReceivedMessage> batch = [.. Messages.Where(m => !locked.Contains(m.SequenceNumber)).Take(maxMessages)];
                locked.UnionWith(batch.Select(m => m.SequenceNumber));
                broker.Received += batch.Count;
                return Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>(batch);
            }

            public override async Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
            {
                await broker.Stall(cancellationToken);
                lock (broker.gate) Messages.Remove(message);
            }

            public override async Task AbandonMessageAsync(ServiceBusReceivedMessage message, IDictionary<string, object>? propertiesToModify = null,
                CancellationToken cancellationToken = default)
            {
                await broker.Stall(cancellationToken, broker.AbandonStalled);
                lock (broker.gate) broker.Abandoned.Add(message.SequenceNumber);
            }

            public override Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        private sealed class Sender(FakeBroker broker, string topic) : ServiceBusSender
        {
            public override async Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
            {
                await broker.Stall(cancellationToken, broker.SendStalled);
                if (broker.SendFailure is { } failure) throw failure;
                if (message.MessageId == broker.RefusedMessageId) throw new ServiceBusException("busy", ServiceBusFailureReason.ServiceBusy);
                lock (broker.gate) broker.Sent.Add((topic, message));
            }

            public override Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }
}

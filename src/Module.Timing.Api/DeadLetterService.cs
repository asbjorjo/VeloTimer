using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using VeloTime.Agent.Interface;
using VeloTime.Module.Common.Azure;
using VeloTime.Module.Common.Operations;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.Module.Timing.Api;

/// <summary>Service Bus could not be reached or refused this host's identity.</summary>
public sealed class DeadLettersUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Lets operators review the dead-letter queues of every declared subscription, and resubmit or delete messages, without
/// the Azure portal. It lives in the Timing API because that API already holds an operator-facing Service Bus
/// connection; it covers the other services' subscriptions too. Reading peeks, so it never locks or changes a message.
/// </summary>
public sealed class DeadLetterService(ServiceBusClient? client, ILogger<DeadLetterService> logger, TimeProvider time) : IAsyncDisposable
{
    /// <summary>
    /// The subscriptions declared in the topology (a test keeps them equal to topology.json). The per-agent control
    /// subscriptions are left out: an old command must not be sent to an agent again.
    /// </summary>
    public static readonly IReadOnlyList<DeadLetterSubscription> Subscriptions =
    [
        new("velotime-agent", "timing"),
        new("velotime-agent", "timing-replay"),
        new("velotime-agent", "infrastructure"),
        new("velotime-timing", "statistics"),
        new("velotime-timing", "statistics-replay"),
        new("velotime-timing", "conditions"),
        new("velotime-facilities", "statistics"),
        new("velotime-statistics", "export"),
    ];

    // Service Bus Standard throttles the whole namespace, live timing included, above 1,000 credits a second, and every
    // message peeked, received or settled costs one. Opening the page costs at most about 500 (the counts and one page), an
    // action about twice its search limit, spread over its round trips.
    public const int CountLimit = 50;
    public const int MaxPageSize = 100;
    /// <summary>Most messages one resubmit or delete reads from the front of the queue to find the ones it wants.</summary>
    public const int SearchLimit = 300;
    private const int Batch = 100;
    private const int Parallelism = 8;
    private const int CountParallelism = 2;

    /// <summary>
    /// How long a read may take, and how long one resubmit or delete looks for its messages, acts on them, and gives the
    /// others back: under 10 seconds together, so an operator gets an answer even when the broker throttles (the client
    /// library then waits 10 seconds by itself).
    /// </summary>
    private static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan SearchBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FinishBudget = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan GiveBackBudget = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan CloseBudget = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ReceiveWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MissingWait = TimeSpan.FromMilliseconds(500);
    private static readonly string[] DeadLetterProperties = ["DeadLetterReason", "DeadLetterErrorDescription"];

    /// <summary>The host's connection with short retries: an operator waits for the answer.</summary>
    public static ServiceBusClient? CreateClient(MessageBusConnection connection) => !connection.IsConfigured ? null
        : connection.CreateClient(new ServiceBusClientOptions
        {
            RetryOptions = new ServiceBusRetryOptions { MaxRetries = 1, Delay = TimeSpan.FromMilliseconds(200), TryTimeout = TimeSpan.FromSeconds(4) }
        });

    public static DeadLetterSubscription? Find(string topic, string subscription) =>
        Subscriptions.FirstOrDefault(s => s.Topic == topic && s.Subscription == subscription);

    /// <summary>
    /// Every declared subscription with its dead-letter count. A subscription the namespace lacks counts as empty, and one
    /// that cannot be read is marked so, without hiding the others. Fails when none can be read.
    /// </summary>
    public Task<IReadOnlyList<DeadLetterQueueDTO>> GetQueuesAsync(CancellationToken cancellationToken) => Read<IReadOnlyList<DeadLetterQueueDTO>>(async token =>
    {
        var queues = new DeadLetterQueueDTO[Subscriptions.Count];
        var failures = new ConcurrentBag<Exception>();
        await Parallel.ForAsync(0, queues.Length, new ParallelOptions { MaxDegreeOfParallelism = CountParallelism, CancellationToken = cancellationToken }, async (index, _) =>
        {
            var subscription = Subscriptions[index];
            try
            {
                var messages = await PeekAsync(subscription, 0, CountLimit, token);
                queues[index] = new DeadLetterQueueDTO(subscription.Topic, subscription.Subscription, messages.Count, messages.Count == CountLimit,
                    messages.Count == 0 ? null : messages.Min(m => m.EnqueuedTime));
            }
            catch (Exception exception) when (exception is ServiceBusException or TimeoutException
                || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "The dead-letter queue of {Topic}/{Subscription} could not be read", subscription.Topic, subscription.Subscription);
                failures.Add(exception);
                queues[index] = new DeadLetterQueueDTO(subscription.Topic, subscription.Subscription, 0, false, null, Unavailable: true);
            }
        });
        if (failures.Count == queues.Length) ExceptionDispatchInfo.Throw(failures.First());
        return queues;
    }, cancellationToken);

    public Task<DeadLetterPage> GetPageAsync(DeadLetterSubscription subscription, long from, int take, CancellationToken cancellationToken) => Read(async token =>
    {
        // One more than asked for tells whether there is another page.
        var messages = await PeekAsync(subscription, from, take + 1, token);
        return new DeadLetterPage(messages.Take(take).Select(ToDto).ToList(), messages.Count > take ? messages[take].SequenceNumber : null);
    }, cancellationToken);

    public Task<DeadLetterDetailDTO?> GetAsync(DeadLetterSubscription subscription, long sequenceNumber, CancellationToken cancellationToken) => Read(async token =>
    {
        var message = (await PeekAsync(subscription, sequenceNumber, 1, token)).FirstOrDefault();
        if (message?.SequenceNumber != sequenceNumber) return null;
        var (body, base64) = ReadBody(message.Body);
        return new DeadLetterDetailDTO(ToDto(message), message.ContentType, body, base64, message.ApplicationProperties
            .Where(property => !DeadLetterProperties.Contains(property.Key))
            .OrderBy(property => property.Key, StringComparer.Ordinal)
            .ToDictionary(property => property.Key, property => Convert.ToString(property.Value, CultureInfo.InvariantCulture) ?? ""));
    }, cancellationToken);

    /// <summary>
    /// Sends the messages to their topic again with the same id, session and properties, and removes each from the
    /// dead-letter queue once it is sent. A failure in between leaves the message in both places, which the
    /// idempotent handlers accept.
    /// </summary>
    public Task<DeadLetterActionResult> ResubmitAsync(DeadLetterSubscription subscription, IReadOnlyCollection<long> sequenceNumbers,
        Guid? userId, CancellationToken cancellationToken) => ActAsync(subscription, sequenceNumbers, resubmit: true, userId, cancellationToken);

    /// <summary>Removes the messages for good.</summary>
    public Task<DeadLetterActionResult> DeleteAsync(DeadLetterSubscription subscription, IReadOnlyCollection<long> sequenceNumbers,
        Guid? userId, CancellationToken cancellationToken) => ActAsync(subscription, sequenceNumbers, resubmit: false, userId, cancellationToken);

    /// <summary>
    /// Service Bus cannot receive a message by its sequence number, so this receives the queue from its oldest message,
    /// acts on the wanted ones, and gives the others back. A message behind more than <see cref="SearchLimit"/> older ones
    /// is out of reach until those are handled.
    /// </summary>
    private Task<DeadLetterActionResult> ActAsync(DeadLetterSubscription subscription, IReadOnlyCollection<long> sequenceNumbers, bool resubmit,
        Guid? userId, CancellationToken cancellationToken) => Guard(async () =>
    {
        var wanted = sequenceNumbers.ToHashSet();
        var remaining = new ConcurrentDictionary<long, byte>(wanted.Select(number => KeyValuePair.Create(number, (byte)0)));
        var completed = 0;
        var others = new ConcurrentBag<ServiceBusReceivedMessage>();
        var started = time.GetTimestamp();
        // Not the caller's token: a message that was sent must also be removed, even when the caller has gone.
        using var finish = new CancellationTokenSource(FinishBudget, time);
        // A receive may outlast its wait time when the broker throttles.
        using var searchLimit = new CancellationTokenSource(SearchBudget + TimeSpan.FromSeconds(1), time);
        using var search = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, searchLimit.Token);
        var receiver = CreateReceiver(subscription);
        var sender = resubmit ? Client.CreateSender(subscription.Topic) : null;
        try
        {
            for (var read = 0; wanted.Count > 0 && read < SearchLimit && SearchBudget - time.GetElapsedTime(started) is var left && left > TimeSpan.Zero;)
            {
                IReadOnlyList<ServiceBusReceivedMessage> batch;
                try { batch = await receiver.ReceiveMessagesAsync(Math.Min(Batch, SearchLimit - read), left < ReceiveWait ? left : ReceiveWait, search.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { break; }
                catch (Exception exception) when (completed > 0 && IsBrokerFailure(exception))
                {
                    // Report what was done; the rest is returned as remaining.
                    logger.LogWarning(exception, "Receiving more dead letters failed on {Topic}/{Subscription}", subscription.Topic, subscription.Subscription);
                    break;
                }
                if (batch.Count == 0) break;
                read += batch.Count;
                var matches = batch.Where(message => wanted.Remove(message.SequenceNumber)).ToList();
                foreach (var message in batch.Except(matches)) others.Add(message);
                await Parallel.ForEachAsync(matches, new ParallelOptions { MaxDegreeOfParallelism = Parallelism }, async (message, _) =>
                {
                    if (finish.IsCancellationRequested || !await FinishAsync(receiver, sender, subscription, message, userId, finish.Token))
                    {
                        others.Add(message);
                        return;
                    }
                    remaining.TryRemove(message.SequenceNumber, out byte _);
                    Interlocked.Increment(ref completed);
                });
            }
        }
        finally
        {
            // Without this they stay locked, and hidden from the next request, until their lock runs out.
            using var giveBack = new CancellationTokenSource(GiveBackBudget, time);
            await Parallel.ForEachAsync(others, new ParallelOptions { MaxDegreeOfParallelism = Parallelism },
                async (message, _) => await GiveBackAsync(receiver, message, giveBack.Token));
            await CloseAsync(receiver.CloseAsync);
            if (sender is not null) await CloseAsync(sender.CloseAsync);
        }
        return new DeadLetterActionResult(completed, remaining.Keys.Order().ToList());
    });

    /// <summary>Sends (when resubmitting) and removes one received message; false leaves it in the dead-letter queue.</summary>
    private async Task<bool> FinishAsync(ServiceBusReceiver receiver, ServiceBusSender? sender, DeadLetterSubscription subscription,
        ServiceBusReceivedMessage message, Guid? userId, CancellationToken cancellationToken)
    {
        var action = sender is null ? "delete" : "resubmit";
        try
        {
            if (sender is not null) await sender.SendMessageAsync(new ServiceBusMessage(message), cancellationToken);
            await receiver.CompleteMessageAsync(message, cancellationToken);
            logger.LogInformation("Dead letter {Action} by user {UserId} on {Topic}/{Subscription}: {MessageName} {MessageId} (sequence {SequenceNumber})",
                action, userId, subscription.Topic, subscription.Subscription, MessageName(message), message.MessageId, message.SequenceNumber);
            return true;
        }
        catch (Exception exception) when (IsBrokerFailure(exception))
        {
            logger.LogWarning(exception, "Dead letter {Action} failed on {Topic}/{Subscription}: {MessageName} {MessageId} (sequence {SequenceNumber})",
                action, subscription.Topic, subscription.Subscription, MessageName(message), message.MessageId, message.SequenceNumber);
            return false;
        }
    }

    private async Task GiveBackAsync(ServiceBusReceiver receiver, ServiceBusReceivedMessage message, CancellationToken cancellationToken)
    {
        try { await receiver.AbandonMessageAsync(message, cancellationToken: cancellationToken); }
        catch (Exception exception) when (IsBrokerFailure(exception))
        {
            logger.LogDebug(exception, "Dead letter {SequenceNumber} stays locked until its lock expires", message.SequenceNumber);
        }
    }

    /// <summary>
    /// Closes a link. The work is done by then, so a slow or failed close (the receiver first waits for the broker to
    /// return its unused credit) must not turn the answer into an error.
    /// </summary>
    private async Task CloseAsync(Func<CancellationToken, Task> close)
    {
        using var limit = new CancellationTokenSource(CloseBudget, time);
        try { await close(limit.Token); }
        catch (Exception exception) when (IsBrokerFailure(exception))
        {
            logger.LogDebug(exception, "Closing a dead-letter link failed");
        }
    }

    private async Task<List<ServiceBusReceivedMessage>> PeekAsync(DeadLetterSubscription subscription, long from, int limit, CancellationToken cancellationToken)
    {
        var receiver = CreateReceiver(subscription);
        try
        {
            var messages = new List<ServiceBusReceivedMessage>();
            while (messages.Count < limit)
            {
                var batch = await receiver.PeekMessagesAsync(Math.Min(Batch, limit - messages.Count), from, cancellationToken);
                if (batch.Count == 0) break;
                messages.AddRange(batch);
                from = batch[^1].SequenceNumber + 1;
            }
            return messages;
        }
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessagingEntityNotFound) { return []; }
        // Azure answers a peek of a subscription that does not exist with a timeout ("the owner is being closed").
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.ServiceTimeout)
        {
            if (await IsMissingAsync(receiver, cancellationToken)) return [];
            throw;
        }
        finally { await CloseAsync(receiver.CloseAsync); }
    }

    /// <summary>
    /// Whether the namespace lacks the receiver's subscription. Only a receive says so for certain, so this receives one
    /// message, and gives it back when there is one.
    /// </summary>
    private async Task<bool> IsMissingAsync(ServiceBusReceiver receiver, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var message in await receiver.ReceiveMessagesAsync(1, MissingWait, cancellationToken))
                await receiver.AbandonMessageAsync(message, cancellationToken: cancellationToken);
            return false;
        }
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessagingEntityNotFound) { return true; }
        catch (Exception exception) when (IsBrokerFailure(exception))
        {
            logger.LogDebug(exception, "Looking for a missing subscription failed");
            return false;
        }
    }

    private ServiceBusClient Client => client ?? throw new DeadLettersUnavailableException("Service Bus is not configured for the Timing API.");

    private ServiceBusReceiver CreateReceiver(DeadLetterSubscription subscription) => Client.CreateReceiver(subscription.Topic, subscription.Subscription,
        new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter, ReceiveMode = ServiceBusReceiveMode.PeekLock });

    private static bool IsBrokerFailure(Exception exception) => exception is ServiceBusException or UnauthorizedAccessException
        or AuthenticationFailedException or TimeoutException or OperationCanceledException;

    /// <summary>A read, however many queues it covers, within <see cref="ReadBudget"/>.</summary>
    private Task<T> Read<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken) => Guard(async () =>
    {
        using var limit = new CancellationTokenSource(ReadBudget, time);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try { return await read(budget.Token); }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Service Bus did not answer in time.", exception);
        }
    });

    private async Task<T> Guard<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (UnauthorizedAccessException exception)
        {
            logger.LogWarning(exception, "Service Bus refused the Timing API access to a dead-letter queue");
            throw new DeadLettersUnavailableException("The Timing API may not read Service Bus. Its identity needs the Azure Service Bus Data Receiver role.", exception);
        }
        catch (AuthenticationFailedException exception)
        {
            logger.LogWarning(exception, "The Timing API could not sign in to Azure for a dead-letter request");
            throw new DeadLettersUnavailableException("The Timing API could not sign in to Azure. Try again shortly.", exception);
        }
        catch (Exception exception) when (exception is ServiceBusException or TimeoutException)
        {
            logger.LogWarning(exception, "Service Bus failed while handling a dead-letter request");
            throw new DeadLettersUnavailableException("Service Bus could not be reached. Try again shortly.", exception);
        }
    }

    private static DeadLetterDTO ToDto(ServiceBusReceivedMessage message) => new(message.SequenceNumber, message.MessageId, MessageName(message),
        message.SessionId, Property(message, AgentControl.AgentIdHeader), message.EnqueuedTime, message.DeadLetterReason,
        message.DeadLetterErrorDescription, message.DeliveryCount);

    private static string? MessageName(ServiceBusReceivedMessage message) => Property(message, "MessageName") ?? message.Subject;

    private static string? Property(ServiceBusReceivedMessage message, string name) =>
        message.ApplicationProperties.TryGetValue(name, out var value) ? value?.ToString() : null;

    private static (string Body, bool Base64) ReadBody(BinaryData body)
    {
        try { return (new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(body.ToMemory().Span), false); }
        catch (DecoderFallbackException) { return (Convert.ToBase64String(body.ToMemory().Span), true); }
    }

    public ValueTask DisposeAsync() => client?.DisposeAsync() ?? ValueTask.CompletedTask;
}

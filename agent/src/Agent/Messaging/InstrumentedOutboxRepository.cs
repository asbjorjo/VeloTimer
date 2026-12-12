using SlimMessageBus.Host.Outbox;
using SlimMessageBus.Host.Outbox.PostgreSql;

namespace VeloTime.Agent.Messaging;

/// <summary>
/// Wraps the outbox repository the SlimMessageBus sending loop uses, to count delivered and failed messages and time
/// each poll from lock to outcome. Every call goes to the inner repository; the only change is that locked messages are
/// routed to the bus that publishes agent messages now (<see cref="OutboxBusRoute"/>).
/// </summary>
internal sealed class InstrumentedOutboxRepository(IPostgreSqlMessageOutboxRepository inner, Metrics metrics, TimeProvider time,
    OutboxBusRoute? route = null)
    : IOutboxMessageRepository<PostgreSqlOutboxMessage>
{
    // The sending loop uses one repository per loop scope and one poll at a time.
    private long? polledAt;

    public async Task<IReadOnlyCollection<PostgreSqlOutboxMessage>> LockAndSelect(string instanceId, int batchSize, bool tableLock,
        TimeSpan lockDuration, CancellationToken cancellationToken)
    {
        var messages = await inner.LockAndSelect(instanceId, batchSize, tableLock, lockDuration, cancellationToken);
        if (route?.BusName is { } busName)
            foreach (var message in messages) message.BusName = busName;
        polledAt = messages.Count > 0 ? time.GetTimestamp() : null;
        metrics.OutboxPolled(messages.Count);
        return messages;
    }

    public Task AbortDelivery(IReadOnlyCollection<PostgreSqlOutboxMessage> messages, CancellationToken cancellationToken) =>
        inner.AbortDelivery(messages, cancellationToken);

    public async Task UpdateToSent(IReadOnlyCollection<PostgreSqlOutboxMessage> messages, CancellationToken cancellationToken)
    {
        await inner.UpdateToSent(messages, cancellationToken);
        metrics.OutboxSent(messages.Count, SincePoll());
    }

    public async Task IncrementDeliveryAttempt(IReadOnlyCollection<PostgreSqlOutboxMessage> messages, int maxDeliveryAttempts,
        CancellationToken cancellationToken)
    {
        await inner.IncrementDeliveryAttempt(messages, maxDeliveryAttempts, cancellationToken);
        metrics.OutboxSendFailed(messages.Count, SincePoll());
    }

    public Task<int> DeleteSent(DateTimeOffset olderThan, int batchSize, CancellationToken cancellationToken) =>
        inner.DeleteSent(olderThan, batchSize, cancellationToken);

    public Task<bool> RenewLock(string instanceId, TimeSpan lockDuration, CancellationToken cancellationToken) =>
        inner.RenewLock(instanceId, lockDuration, cancellationToken);

    private TimeSpan? SincePoll() => polledAt is { } at ? time.GetElapsedTime(at) : null;
}

/// <summary>
/// The bus outbox messages are sent through. Every agent message goes to the agent topic, so when an agent moves from
/// static mode (one bus) to enrollment (a send child bus), messages still pending from before are sent by the new bus
/// instead of being aborted as having no matching bus. Null keeps the bus each message was written with.
/// </summary>
internal sealed record OutboxBusRoute(string? BusName);

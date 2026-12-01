using SlimMessageBus.Host.Outbox;
using SlimMessageBus.Host.Outbox.PostgreSql;

namespace VeloTime.Agent.Messaging;

/// <summary>
/// Wraps the outbox repository the SlimMessageBus sending loop uses, to count delivered and failed messages and time
/// each poll from lock to outcome. Behaviour is unchanged; every call goes to the inner repository.
/// </summary>
internal sealed class InstrumentedOutboxRepository(IPostgreSqlMessageOutboxRepository inner, Metrics metrics, TimeProvider time)
    : IOutboxMessageRepository<PostgreSqlOutboxMessage>
{
    // The sending loop uses one repository per loop scope and one poll at a time.
    private long? polledAt;

    public async Task<IReadOnlyCollection<PostgreSqlOutboxMessage>> LockAndSelect(string instanceId, int batchSize, bool tableLock,
        TimeSpan lockDuration, CancellationToken cancellationToken)
    {
        var messages = await inner.LockAndSelect(instanceId, batchSize, tableLock, lockDuration, cancellationToken);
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

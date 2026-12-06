using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SlimMessageBus.Host;
using SlimMessageBus.Host.Outbox;
using SlimMessageBus.Host.Outbox.PostgreSql;
using OpenTelemetry.Metrics;

namespace VeloTime.Module.Common.Operations;

public static class OutboxDeliveryMetricsExtensions
{
    /// <summary>
    /// Counts the messages the PostgreSQL outbox sending loop delivers and fails, and times each poll, into
    /// <see cref="MessagingMetrics"/> tagged <c>outbox=<paramref name="name"/></c>. Call after <c>AddOutboxUsingDbContext</c>.
    /// </summary>
    public static MessageBusBuilder AddOutboxDeliveryMetrics(this MessageBusBuilder mbb, string name)
    {
        mbb.PostConfigurationActions.Add(services =>
        {
            services.AddMetrics();
            services.TryAddSingleton<MessagingMetrics>();
            services.TryAddSingleton(TimeProvider.System);
            services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter(MessagingMetrics.MeterName));
            services.Replace(ServiceDescriptor.Scoped<IOutboxMessageRepository<PostgreSqlOutboxMessage>>(provider =>
                new InstrumentedOutboxRepository(provider.GetRequiredService<IPostgreSqlMessageOutboxRepository>(),
                    provider.GetRequiredService<MessagingMetrics>(), name, provider.GetRequiredService<TimeProvider>())));
        });
        return mbb;
    }
}

/// <summary>
/// Wraps the outbox repository the SlimMessageBus sending loop uses, to count delivered and failed messages and time
/// each poll from lock to outcome. Behaviour is unchanged; every call goes to the inner repository.
/// </summary>
public sealed class InstrumentedOutboxRepository(IPostgreSqlMessageOutboxRepository inner, MessagingMetrics metrics, string outbox,
    TimeProvider time) : IOutboxMessageRepository<PostgreSqlOutboxMessage>
{
    // The sending loop uses one repository per loop scope and one poll at a time.
    private long? polledAt;

    public async Task<IReadOnlyCollection<PostgreSqlOutboxMessage>> LockAndSelect(string instanceId, int batchSize, bool tableLock,
        TimeSpan lockDuration, CancellationToken cancellationToken)
    {
        var messages = await inner.LockAndSelect(instanceId, batchSize, tableLock, lockDuration, cancellationToken);
        polledAt = messages.Count > 0 ? time.GetTimestamp() : null;
        metrics.OutboxPolled(outbox, messages.Count);
        return messages;
    }

    public Task AbortDelivery(IReadOnlyCollection<PostgreSqlOutboxMessage> messages, CancellationToken cancellationToken) =>
        inner.AbortDelivery(messages, cancellationToken);

    public async Task UpdateToSent(IReadOnlyCollection<PostgreSqlOutboxMessage> messages, CancellationToken cancellationToken)
    {
        await inner.UpdateToSent(messages, cancellationToken);
        metrics.OutboxSent(outbox, messages.Count, SincePoll());
    }

    public async Task IncrementDeliveryAttempt(IReadOnlyCollection<PostgreSqlOutboxMessage> messages, int maxDeliveryAttempts,
        CancellationToken cancellationToken)
    {
        await inner.IncrementDeliveryAttempt(messages, maxDeliveryAttempts, cancellationToken);
        metrics.OutboxSendFailed(outbox, messages.Count, SincePoll());
    }

    public Task<int> DeleteSent(DateTimeOffset olderThan, int batchSize, CancellationToken cancellationToken) =>
        inner.DeleteSent(olderThan, batchSize, cancellationToken);

    public Task<bool> RenewLock(string instanceId, TimeSpan lockDuration, CancellationToken cancellationToken) =>
        inner.RenewLock(instanceId, lockDuration, cancellationToken);

    private TimeSpan? SincePoll() => polledAt is { } at ? time.GetElapsedTime(at) : null;
}

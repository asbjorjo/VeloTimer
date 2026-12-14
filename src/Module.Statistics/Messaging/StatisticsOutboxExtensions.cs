using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SlimMessageBus;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Outbox;
using SlimMessageBus.Host.Outbox.PostgreSql.DbContext;
using VeloTime.Module.Common.Operations;
using VeloTime.Module.Statistics.Interface.Messages;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Messaging;

/// <summary>
/// Statistics events (docs/session-export-plan.md, phase 3) on the <see cref="Topic"/> topic, written to
/// <c>statistics.smb_outbox</c> in the recompute transaction and sent by the outbox. Both processor lanes recompute, so
/// both write to and send from the same table.
/// </summary>
public static class StatisticsOutboxExtensions
{
    public const string Topic = "velotime-statistics";

    public static MessageBusBuilder AddStatisticsEventsWithOutbox(this MessageBusBuilder mbb)
    {
        mbb.Produce<RidingSessionChangedV1>(producer => producer
            .DefaultTopic(Topic)
            .WithModifier((message, transportMessage) => transportMessage.MessageId = message.EventId.ToString()));
        mbb.UseOutbox();
        mbb.AddOutboxUsingDbContext<StatisticsDbContext>(options =>
        {
            options.PostgreSqlSettings.DatabaseSchemaName = "statistics";
            options.MaintainSequence = true;
            options.PollBatchSize = 100;
            options.PollIdleSleep = TimeSpan.FromSeconds(5);
            options.MaxDeliveryAttempts = int.MaxValue;
            // A full recompute can write one event per owned session: purge delivered rows after an hour, as Timing does.
            options.MessageCleanup = new OutboxMessageCleanupSettings
            {
                Enabled = true,
                BatchSize = 1000,
                Age = TimeSpan.FromHours(1),
                Interval = TimeSpan.FromMinutes(10)
            };
        });
        mbb.AddOutboxDeliveryMetrics("statistics");
        return mbb;
    }
}

/// <summary>Enqueues Statistics events in the caller's transaction; the caller commits.</summary>
public interface IStatisticsEventPublisher
{
    Task EnqueueAsync(IReadOnlyList<RidingSessionChangedV1> events, CancellationToken cancellationToken);
}

internal sealed class StatisticsEventPublisher(StatisticsDbContext storage, IMessageBus bus) : IStatisticsEventPublisher
{
    public async Task EnqueueAsync(IReadOnlyList<RidingSessionChangedV1> events, CancellationToken cancellationToken)
    {
        if (events.Count == 0) return;
        if (!storage.Database.IsNpgsql() || storage.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Statistics events require an active PostgreSQL StatisticsDbContext transaction.");
        foreach (var message in events)
            await bus.Publish(message, cancellationToken: cancellationToken);
    }
}

public static class StatisticsEventPublisherExtensions
{
    public static IServiceCollection AddStatisticsEventPublisher(this IServiceCollection services) =>
        services.AddScoped<IStatisticsEventPublisher, StatisticsEventPublisher>();
}

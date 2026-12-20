using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Outbox;
using SlimMessageBus.Host.Outbox.PostgreSql.DbContext;
using VeloTime.Agent.Interface;
using VeloTime.Module.Common.Operations;
using VeloTime.Agent.Interface.Messages.Control;
using VeloTime.Module.Timing.Interface.Messages;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Messaging;

public static class TimingOutboxExtensions
{
    public const string Topic = "velotime-timing";

    /// <summary>How long a command to an agent stays deliverable; an offline agent must not act on stale commands.</summary>
    /// <summary>Configuration key for the outbox poll batch size (<see cref="DefaultPollBatchSize"/> when unset).</summary>
    public const string PollBatchSizeKey = "Messaging:Outbox:PollBatchSize";
    public const int DefaultPollBatchSize = 100;
    // At most one Service Bus bulk chunk (MaxMessagesPerTransaction = 100) per topic per poll: SlimMessageBus keeps sending
    // later chunks after a failed one, so a larger poll could let later events overtake a failure.
    public const int MaxPollBatchSize = 100;

    public static readonly TimeSpan AgentCommandTimeToLive = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Registers every Timing-owned event producer and the shared <c>timing.smb_outbox</c>.
    /// Timing.Api and Timing.Processor both write to and dispatch from the same outbox table,
    /// so both hosts must be able to produce every message type that either of them enqueues.
    /// </summary>
    public static MessageBusBuilder AddTimingEventsWithOutbox(this MessageBusBuilder mbb, int pollBatchSize = DefaultPollBatchSize)
    {
        if (pollBatchSize is < 1 or > MaxPollBatchSize)
            throw new ArgumentOutOfRangeException(nameof(pollBatchSize), $"The Timing outbox poll batch size must be between 1 and {MaxPollBatchSize}.");
        mbb.Produce<TransponderOwnershipChanged>(producer => producer
            .DefaultTopic(Topic)
            .WithModifier((message, transportMessage) =>
            {
                transportMessage.SessionId = message.TransponderId.ToString();
                transportMessage.MessageId = message.EventId.ToString();
            }));
        mbb.Produce<PassingRecordedV1>(producer => producer
            .DefaultTopic(Topic)
            .WithModifier((message, transportMessage) =>
            {
                transportMessage.SessionId = message.TransponderId.ToString();
                transportMessage.MessageId = message.PassingId.ToString();
            }));
        mbb.Produce<InstallationFacilityChangedV1>(producer => producer
            .DefaultTopic(Topic)
            .WithModifier((message, transportMessage) =>
            {
                transportMessage.SessionId = message.InstallationId.ToString();
                transportMessage.MessageId = message.EventId.ToString();
            }));
        // Sensor readings for Conditions (docs/atmospheric-conditions-plan.md, phase 4): no session, any order is fine.
        mbb.Produce<FacilityAtmosphericReadingV1>(producer => producer
            .DefaultTopic(Topic)
            .WithModifier((message, transportMessage) =>
            {
                transportMessage.MessageId = $"{message.InstallationId}:{message.SensorId}:{message.Time.Ticks}";
                // Superseded within minutes; an old reading is not worth delivering after an outage of a day.
                transportMessage.TimeToLive = TimeSpan.FromDays(1);
            }));
        // Commands to agents go to the control topic. Each agent's subscription filters on the AgentId property.
        mbb.Produce<ReportCapabilitiesCommandV1>(producer => producer
            .DefaultTopic(AgentControl.Topic)
            .WithModifier((message, transportMessage) =>
            {
                transportMessage.ApplicationProperties[AgentControl.AgentIdHeader] = message.AgentId;
                transportMessage.MessageId = message.RequestId.ToString();
                transportMessage.TimeToLive = AgentCommandTimeToLive;
            }));
        mbb.Produce<ReplayPassingsCommandV1>(producer => producer
            .DefaultTopic(AgentControl.Topic)
            .WithModifier((message, transportMessage) =>
            {
                transportMessage.ApplicationProperties[AgentControl.AgentIdHeader] = message.AgentId;
                transportMessage.MessageId = message.RequestId.ToString();
                // Service Bus drops the command once it expires; the agent also rejects an expired one it receives.
                var remaining = message.ExpiresAtUtc - DateTime.UtcNow;
                transportMessage.TimeToLive = remaining > TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1);
            }));
        // Only a hint: the agent fetches the configuration itself (docs/agent-remote-configuration-plan.md, section 4).
        mbb.Produce<ConfigurationChangedV1>(producer => producer
            .DefaultTopic(AgentControl.Topic)
            .WithModifier((message, transportMessage) =>
            {
                transportMessage.ApplicationProperties[AgentControl.AgentIdHeader] = message.AgentId;
                transportMessage.MessageId = message.RequestId.ToString();
                transportMessage.TimeToLive = AgentCommandTimeToLive;
            }));
        mbb.UseOutbox();
        mbb.AddOutboxUsingDbContext<TimingDbContext>(options =>
        {
            options.PostgreSqlSettings.DatabaseSchemaName = "timing";
            options.MaintainSequence = true;
            // Each poll locks the oldest events in timestamp order and sends them per topic as Service Bus batches.
            // The bulk send reports only a delivered prefix: the first failed batch stops the rest, and the failed
            // events and every later one on that topic stay pending, so a failed oldest event is never overtaken.
            options.PollBatchSize = pollBatchSize;
            options.PollIdleSleep = TimeSpan.FromSeconds(5);
            options.MaxDeliveryAttempts = int.MaxValue;
            // Delivered messages are purged an hour after they were written; pending ones are never touched. Each run
            // deletes in batches until nothing old is left. A short age matters during replays, which write millions of
            // rows within hours (after the dev legacy replays, three-day retention held 1.2M delivered rows, 1.1 GiB, in timing).
            options.MessageCleanup = new OutboxMessageCleanupSettings
            {
                Enabled = true,
                BatchSize = 1000,
                Age = TimeSpan.FromHours(1),
                Interval = TimeSpan.FromMinutes(10)
            };
        });
        mbb.AddOutboxDeliveryMetrics("timing");
        return mbb;
    }
}

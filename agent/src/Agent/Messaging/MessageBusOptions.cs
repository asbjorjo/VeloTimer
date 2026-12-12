namespace VeloTime.Agent.Messaging;

public class MessageBusOptions
{
    public static readonly string Section = "MessageBus";
    public static readonly string ConnectionStringProperty = "MessageBus";

    public string NameSpace { get; set; } = "velotime";
    public string FullyQualifiedNameSpace => $"{NameSpace}.servicebus.windows.net";
    public string TopicName { get; set; } = "velotime-agent";
    /// <summary>Topic the agent receives commands on; its subscription is named after the agent ID.</summary>
    public string ControlTopicName { get; set; } = VeloTime.Agent.Interface.AgentControl.Topic;
    public string QueueName { get; set; } = "velo-passings";
    public int MaxConcurrency { get; set; } = 5;
    public TimeSpan OutboxPollIdleSleep { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>
    /// Outbox messages locked and sent per poll, in order, as Service Bus batches. 1 restores one send per message.
    /// A failed send leaves that message and every later one pending, so order is kept.
    /// </summary>
    public int OutboxPollBatchSize { get; set; } = DefaultOutboxPollBatchSize;
    /// <summary>How often the outbox backlog gauges are sampled from AgentDb.</summary>
    public TimeSpan OutboxSampleInterval { get; set; } = TimeSpan.FromSeconds(15);
    public const int DefaultOutboxPollBatchSize = 100;
    // SlimMessageBus dispatches a poll per topic in chunks of the transport's MaxMessagesPerTransaction (100 for Service Bus)
    // and keeps sending later chunks after a failed one, so a larger poll could let later messages overtake a failure.
    public const int MaxOutboxPollBatchSize = 100;
    public string ConnectionString { get; set; } = string.Empty;
}

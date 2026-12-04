using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace VeloTime.Agent;

public class Metrics
{
    /// <summary>The <c>outbox</c> tag on the agent's outbox instruments, matching the server-side <c>VeloTime.Messaging</c> ones.</summary>
    public const string OutboxName = "agent";

    private static readonly KeyValuePair<string, object?> OutboxTag = new("outbox", OutboxName);

    private readonly Counter<int> _passingsProcessed;
    private readonly Histogram<double> _passingProcessingTime;
    private readonly Counter<long> _outboxEnqueued;
    private readonly Counter<long> _outboxSent;
    private readonly Counter<long> _outboxSendFailures;
    private readonly Histogram<int> _outboxDispatchSize;
    private readonly Histogram<double> _outboxDispatchDuration;
    private readonly Counter<long> _outboxSampleFailures;
    private volatile OutboxSample? _outbox;
    private volatile Func<bool>? _tokenExpired;

    public Metrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create("VeloTime.Agent");

        _passingsProcessed = meter.CreateCounter<int>(
            name: "velotime.agent.passings_sent",
            unit: "passings",
            description: "Number of processed passings from the system");
        _passingProcessingTime = meter.CreateHistogram<double>(
            name: "velotime.agent.passings_sent_time",
            description: "Time taken to process a passing from the system");

        // Same instrument names as the server outboxes (VeloTime.Messaging), tagged outbox=agent.
        meter.CreateObservableGauge("velotime.messaging.outbox.pending",
            () => _outbox is { } o ? [new Measurement<long>(o.Pending, OutboxTag)] : Array.Empty<Measurement<long>>(),
            unit: "{message}", description: "Outbox messages not yet delivered (excludes aborted)");
        meter.CreateObservableGauge("velotime.messaging.outbox.oldest_age",
            () => _outbox is { } o ? [new Measurement<double>(o.OldestAgeSeconds, OutboxTag)] : Array.Empty<Measurement<double>>(),
            unit: "s", description: "Age of the oldest undelivered outbox message; 0 when the outbox is drained");
        meter.CreateObservableGauge("velotime.messaging.outbox.aborted",
            () => _outbox is { } o ? [new Measurement<long>(o.Aborted, OutboxTag)] : Array.Empty<Measurement<long>>(),
            unit: "{message}", description: "Outbox messages whose delivery was aborted and that will never be sent");
        _outboxEnqueued = meter.CreateCounter<long>("velotime.messaging.outbox.enqueued",
            unit: "{message}", description: "Messages durably accepted into the outbox, by message type");
        _outboxSent = meter.CreateCounter<long>("velotime.messaging.outbox.sent",
            unit: "{message}", description: "Outbox messages delivered to Service Bus");
        _outboxSendFailures = meter.CreateCounter<long>("velotime.messaging.outbox.send_failures",
            unit: "{message}", description: "Outbox messages whose delivery attempt failed and that stay pending");
        _outboxDispatchSize = meter.CreateHistogram<int>("velotime.messaging.outbox.dispatch.size",
            unit: "{message}", description: "Messages locked by one outbox poll");
        _outboxDispatchDuration = meter.CreateHistogram<double>("velotime.messaging.outbox.dispatch.duration",
            unit: "s", description: "Time from locking an outbox poll's messages to recording their delivery outcome");
        _outboxSampleFailures = meter.CreateCounter<long>("velotime.messaging.monitor.failures",
            description: "Failed outbox samples, by monitor");
        // Enrolled agents only (static mode has no tokens): 1 while the Service Bus tokens are missing or expired.
        meter.CreateObservableGauge("velotime.agent.token.expired",
            () => _tokenExpired is { } expired ? [new Measurement<int>(expired() ? 1 : 0)] : Array.Empty<Measurement<int>>(),
            description: "1 while the agent's Service Bus tokens are missing or expired, else 0");
    }

    public void ProcessedPassing(int count, Activity? activity = default)
    {
        _passingsProcessed.Add(count);
        if (activity == null) return;
        _passingProcessingTime.Record((DateTime.UtcNow - activity.StartTimeUtc).TotalMilliseconds);
    }

    internal void OutboxEnqueued(string messageType, int count)
    {
        if (count > 0) _outboxEnqueued.Add(count, OutboxTag, new("message_type", messageType));
    }

    internal void OutboxPolled(int count)
    {
        if (count > 0) _outboxDispatchSize.Record(count, OutboxTag);
    }

    internal void OutboxSent(int count, TimeSpan? sincePoll)
    {
        if (count <= 0) return;
        _outboxSent.Add(count, OutboxTag);
        if (sincePoll is { } elapsed) _outboxDispatchDuration.Record(elapsed.TotalSeconds, OutboxTag, new("outcome", "sent"));
    }

    internal void OutboxSendFailed(int count, TimeSpan? sincePoll)
    {
        if (count <= 0) return;
        _outboxSendFailures.Add(count, OutboxTag);
        if (sincePoll is { } elapsed) _outboxDispatchDuration.Record(elapsed.TotalSeconds, OutboxTag, new("outcome", "failed"));
    }

    internal void ObserveOutbox(long pending, long aborted, DateTime? oldestUtc, DateTime observedAtUtc) =>
        _outbox = new(pending, aborted, oldestUtc is { } at ? Math.Max(0, (observedAtUtc - at).TotalSeconds) : 0);

    internal void ObserveTokenExpired(Func<bool> expired) => _tokenExpired = expired;

    internal void OutboxSampleFailed() =>
        _outboxSampleFailures.Add(1, new KeyValuePair<string, object?>("monitor", $"outbox:{OutboxName}"));

    private sealed record OutboxSample(long Pending, long Aborted, double OldestAgeSeconds);
}

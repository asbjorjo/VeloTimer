using System.Net;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>Sample dead letters in memory: two queues with messages, one empty.</summary>
public sealed class FakeDeadLetterService : IDeadLetterService
{
    public static readonly DateTimeOffset Start = new(2026, 12, 8, 17, 4, 0, TimeSpan.Zero);

    public Dictionary<(string Topic, string Subscription), List<DeadLetterDTO>> Queues { get; } = new()
    {
        [("velotime-agent", "timing")] = [.. Enumerable.Range(1, 10).Select(n => Letter(n, "PassingObservedV1", "loop-4", "x2-sola", "MaxDeliveryCountExceeded",
            "Message could not be consumed after 10 delivery attempts."))],
        [("velotime-agent", "infrastructure")] = [Letter(1, "AgentStatusV1", null, "x2-retired", "RevokedAgent", null), Letter(2, null, null, null, null, null)],
        [("velotime-timing", "statistics")] = [],
    };

    public List<(bool Resubmit, IReadOnlyList<long> SequenceNumbers)> Actions { get; } = [];
    public Exception? Failure { get; set; }
    /// <summary>A queue that cannot be read.</summary>
    public (string Topic, string Subscription)? Unavailable { get; set; }
    /// <summary>How many messages one action call reaches.</summary>
    public int Reach { get; set; } = int.MaxValue;

    public static DeadLetterDTO Letter(long number, string? name, string? session, string? agent, string? reason, string? description) =>
        new(number, $"message-{number}", name, session, agent, Start.AddMinutes(number), reason, description, 10);

    public Task<IReadOnlyList<DeadLetterQueueDTO>> GetQueuesAsync(CancellationToken cancellationToken = default) => Answer<IReadOnlyList<DeadLetterQueueDTO>>(() =>
        [.. Queues.Select(queue => new DeadLetterQueueDTO(queue.Key.Topic, queue.Key.Subscription, queue.Value.Count, false,
            queue.Value.FirstOrDefault()?.EnqueuedAtUtc, queue.Key == Unavailable))]);

    public Task<DeadLetterPage> GetPageAsync(string topic, string subscription, long from, int take, CancellationToken cancellationToken = default) => Answer(() =>
    {
        var messages = Queues[(topic, subscription)].Where(message => message.SequenceNumber >= from).ToList();
        return new DeadLetterPage([.. messages.Take(take)], messages.Count > take ? messages[take].SequenceNumber : null);
    });

    public Task<DeadLetterDetailDTO> GetAsync(string topic, string subscription, long sequenceNumber, CancellationToken cancellationToken = default) => Answer(() =>
        new DeadLetterDetailDTO(Queues[(topic, subscription)].FirstOrDefault(message => message.SequenceNumber == sequenceNumber)
                ?? throw new HttpRequestException("Not found", null, HttpStatusCode.NotFound),
            "application/json", """{"SourcePassingId":"5f0f3c52-4a0e-5d0e-9d6c-0d5f6f1f2a10","Time":"2026-12-08T17:05:00.123Z","TransponderType":"ProChip","TransponderId":"106187718","LoopId":"4"}""",
            false, new Dictionary<string, string> { ["AgentId"] = "x2-sola", ["MessageName"] = "PassingObservedV1" }));

    public Task<DeadLetterActionResult> ResubmitAsync(string topic, string subscription, IReadOnlyList<long> sequenceNumbers, CancellationToken cancellationToken = default) =>
        Act(topic, subscription, true, sequenceNumbers);

    public Task<DeadLetterActionResult> DeleteAsync(string topic, string subscription, IReadOnlyList<long> sequenceNumbers, CancellationToken cancellationToken = default) =>
        Act(topic, subscription, false, sequenceNumbers);

    private Task<DeadLetterActionResult> Act(string topic, string subscription, bool resubmit, IReadOnlyList<long> sequenceNumbers) => Answer(() =>
    {
        Actions.Add((resubmit, sequenceNumbers));
        var queue = Queues[(topic, subscription)];
        var done = sequenceNumbers.Take(Reach).Where(number => queue.RemoveAll(message => message.SequenceNumber == number) > 0).ToList();
        return new DeadLetterActionResult(done.Count, [.. sequenceNumbers.Except(done)]);
    });

    private Task<T> Answer<T>(Func<T> answer) => Failure is { } failure ? Task.FromException<T>(failure) : Task.FromResult(answer());
}

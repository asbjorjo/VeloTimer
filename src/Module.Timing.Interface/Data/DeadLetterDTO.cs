namespace VeloTime.Module.Timing.Interface.Data;

/// <summary>One subscription's dead-letter queue.</summary>
/// <param name="Count">Dead-lettered messages, counted up to the service's limit; see <paramref name="CountCapped"/>.</param>
/// <param name="CountCapped">There are at least <paramref name="Count"/> messages; counting stopped at the limit.</param>
/// <param name="OldestEnqueuedAtUtc">When the oldest dead-lettered message was first enqueued; null when the queue is empty.</param>
/// <param name="Unavailable">The queue could not be read, so its count is unknown.</param>
public sealed record DeadLetterQueueDTO(string Topic, string Subscription, int Count, bool CountCapped, DateTimeOffset? OldestEnqueuedAtUtc,
    bool Unavailable = false);

/// <summary>A dead-lettered message without its body.</summary>
/// <param name="SequenceNumber">Identifies the message within its dead-letter queue.</param>
/// <param name="MessageName">The event or command type, such as <c>PassingObservedV1</c>.</param>
/// <param name="AgentId">The agent that sent the message, for agent messages.</param>
public sealed record DeadLetterDTO(long SequenceNumber, string? MessageId, string? MessageName, string? SessionId, string? AgentId,
    DateTimeOffset EnqueuedAtUtc, string? Reason, string? Description, int DeliveryCount);

/// <param name="Messages">Oldest first.</param>
/// <param name="NextSequenceNumber">Pass as <c>from</c> for the next page; null on the last page.</param>
public sealed record DeadLetterPage(IReadOnlyList<DeadLetterDTO> Messages, long? NextSequenceNumber);

/// <param name="Body">The message body as text, or base64 when it is not UTF-8 text.</param>
/// <param name="Properties">The message's application properties, without the dead-letter reason and description.</param>
public sealed record DeadLetterDetailDTO(DeadLetterDTO Message, string? ContentType, string Body, bool BodyIsBase64,
    IReadOnlyDictionary<string, string> Properties);

/// <param name="SequenceNumbers">The messages to act on, at most <see cref="MaxMessages"/>.</param>
public sealed record DeadLetterActionRequest(IReadOnlyList<long> SequenceNumbers)
{
    public const int MaxMessages = 100;
}

/// <param name="Completed">Messages resubmitted or deleted.</param>
/// <param name="Remaining">
/// Requested messages this call did not finish: already gone, held by another operator's request, or not reached in time.
/// Repeating the request for them is safe.
/// </param>
public sealed record DeadLetterActionResult(int Completed, IReadOnlyList<long> Remaining);

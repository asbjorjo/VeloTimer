using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Reviews, resubmits and deletes dead-lettered Service Bus messages for platform admins.</summary>
public interface IDeadLetterService
{
    Task<IReadOnlyList<Timing.DeadLetterQueueDTO>> GetQueuesAsync(CancellationToken cancellationToken = default);

    /// <param name="from">The first sequence number to list; 0 starts with the oldest message.</param>
    Task<Timing.DeadLetterPage> GetPageAsync(string topic, string subscription, long from, int take, CancellationToken cancellationToken = default);

    Task<Timing.DeadLetterDetailDTO> GetAsync(string topic, string subscription, long sequenceNumber, CancellationToken cancellationToken = default);

    /// <param name="sequenceNumbers">At most <see cref="Timing.DeadLetterActionRequest.MaxMessages"/>.</param>
    Task<Timing.DeadLetterActionResult> ResubmitAsync(string topic, string subscription, IReadOnlyList<long> sequenceNumbers, CancellationToken cancellationToken = default);

    /// <param name="sequenceNumbers">At most <see cref="Timing.DeadLetterActionRequest.MaxMessages"/>.</param>
    Task<Timing.DeadLetterActionResult> DeleteAsync(string topic, string subscription, IReadOnlyList<long> sequenceNumbers, CancellationToken cancellationToken = default);
}

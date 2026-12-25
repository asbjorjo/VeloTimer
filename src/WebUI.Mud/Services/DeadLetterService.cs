using System.Text.Json;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Dead-letter review through the Timing API, which checks the caller's permission. Never cached.</summary>
public sealed class DeadLetterService(DeadLetterTimingClient timing) : IDeadLetterService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<IReadOnlyList<Timing.DeadLetterQueueDTO>> GetQueuesAsync(CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
            (IReadOnlyList<Timing.DeadLetterQueueDTO>)Contract<List<Timing.DeadLetterQueueDTO>>(await timing.Client.GetDeadLetterQueuesAsync(cancellationToken)));

    public Task<Timing.DeadLetterPage> GetPageAsync(string topic, string subscription, long from, int take, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
            Contract<Timing.DeadLetterPage>(await timing.Client.GetDeadLettersAsync(topic, subscription, from, take, cancellationToken)));

    public Task<Timing.DeadLetterDetailDTO> GetAsync(string topic, string subscription, long sequenceNumber, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
            Contract<Timing.DeadLetterDetailDTO>(await timing.Client.GetDeadLetterAsync(topic, subscription, sequenceNumber, cancellationToken)));

    public Task<Timing.DeadLetterActionResult> ResubmitAsync(string topic, string subscription, IReadOnlyList<long> sequenceNumbers, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () => Contract<Timing.DeadLetterActionResult>(
            await timing.Client.ResubmitDeadLettersAsync(topic, subscription, new DeadLetterActionRequest { SequenceNumbers = [.. sequenceNumbers] }, cancellationToken)));

    public Task<Timing.DeadLetterActionResult> DeleteAsync(string topic, string subscription, IReadOnlyList<long> sequenceNumbers, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () => Contract<Timing.DeadLetterActionResult>(
            await timing.Client.DeleteDeadLettersAsync(topic, subscription, new DeadLetterActionRequest { SequenceNumbers = [.. sequenceNumbers] }, cancellationToken)));

    /// <summary>The generated types mirror the contract records, so they convert through their JSON form.</summary>
    private static T Contract<T>(object? generated) =>
        JsonSerializer.Deserialize<T>(Newtonsoft.Json.JsonConvert.SerializeObject(generated), Json)
        ?? throw new InvalidDataException("The dead-letter response is invalid.");
}

using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public sealed class DeadLetterHttpService(HttpClient httpClient) : IDeadLetterService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<IReadOnlyList<Timing.DeadLetterQueueDTO>> GetQueuesAsync(CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Timing.DeadLetterQueueDTO>>(HttpMethod.Get, "api/admin/dead-letters", null, cancellationToken) ?? [];

    public Task<Timing.DeadLetterPage> GetPageAsync(string topic, string subscription, long from, int take, CancellationToken cancellationToken = default) =>
        Send<Timing.DeadLetterPage>(HttpMethod.Get, $"{Path(topic, subscription)}?from={from}&take={take}", null, cancellationToken);

    public Task<Timing.DeadLetterDetailDTO> GetAsync(string topic, string subscription, long sequenceNumber, CancellationToken cancellationToken = default) =>
        Send<Timing.DeadLetterDetailDTO>(HttpMethod.Get, $"{Path(topic, subscription)}/{sequenceNumber}", null, cancellationToken);

    public Task<Timing.DeadLetterActionResult> ResubmitAsync(string topic, string subscription, IReadOnlyList<long> sequenceNumbers, CancellationToken cancellationToken = default) =>
        Send<Timing.DeadLetterActionResult>(HttpMethod.Post, $"{Path(topic, subscription)}/resubmit", new Timing.DeadLetterActionRequest(sequenceNumbers), cancellationToken);

    public Task<Timing.DeadLetterActionResult> DeleteAsync(string topic, string subscription, IReadOnlyList<long> sequenceNumbers, CancellationToken cancellationToken = default) =>
        Send<Timing.DeadLetterActionResult>(HttpMethod.Post, $"{Path(topic, subscription)}/delete", new Timing.DeadLetterActionRequest(sequenceNumbers), cancellationToken);

    private static string Path(string topic, string subscription) =>
        $"api/admin/dead-letters/{Uri.EscapeDataString(topic)}/{Uri.EscapeDataString(subscription)}";

    private async Task<T> Send<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken) =>
        await client.SendAsync<T>(method, path, body, cancellationToken) ?? throw new HttpRequestException("The dead-letter response is missing.");
}

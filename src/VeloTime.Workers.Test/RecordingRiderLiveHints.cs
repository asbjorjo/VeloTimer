using VeloTime.Module.Statistics.Service.Live;

namespace VeloTime.Workers.Test;

/// <summary>Collects published live hints instead of sending them to Valkey.</summary>
internal sealed class RecordingRiderLiveHints : IRiderLiveHints
{
    public List<RiderLiveHint> Published { get; } = [];

    public Task PublishAsync(IReadOnlyCollection<RiderLiveHint> hints, CancellationToken cancellationToken)
    {
        Published.AddRange(hints);
        return Task.CompletedTask;
    }

    public Task<IAsyncDisposable> SubscribeAsync(Action<RiderLiveHint> handler, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

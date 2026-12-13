using VeloTime.Module.Statistics.Service.Live;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Delivers published live hints to in-process subscribers instead of Valkey.</summary>
public sealed class InMemoryRiderLiveHints : IRiderLiveHints
{
    private readonly List<Action<RiderLiveHint>> handlers = [];
    private readonly Lock gate = new();
    private readonly TaskCompletionSource subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the API's broker has subscribed.</summary>
    public Task Subscribed => subscribed.Task;

    public Task PublishAsync(IReadOnlyCollection<RiderLiveHint> hints, CancellationToken cancellationToken)
    {
        Action<RiderLiveHint>[] current;
        lock (gate) current = [.. handlers];
        foreach (var hint in hints)
            foreach (var handler in current) handler(hint);
        return Task.CompletedTask;
    }

    public Task<IAsyncDisposable> SubscribeAsync(Action<RiderLiveHint> handler, CancellationToken cancellationToken)
    {
        lock (gate) handlers.Add(handler);
        subscribed.TrySetResult();
        return Task.FromResult<IAsyncDisposable>(new Subscription(this, handler));
    }

    private sealed class Subscription(InMemoryRiderLiveHints owner, Action<RiderLiveHint> handler) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            lock (owner.gate) owner.handlers.Remove(handler);
            return ValueTask.CompletedTask;
        }
    }
}

using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using VeloTime.Module.Statistics.Service.Live;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// Fans the live hints this replica receives out to its open streams (docs/live-rider-feed-plan.md "Stream"). One
/// subscription per replica; each stream gets a one-slot channel, so a burst of hints wakes it once. The broker
/// subscribes in the background and retries, so the API starts and serves reads while Valkey is down; streams then
/// fall back to their periodic refresh.
/// </summary>
public sealed class RiderLiveBroker(IRiderLiveHints hints, IOptions<RiderLiveOptions> options, ILogger<RiderLiveBroker> logger)
    : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<RiderLiveSubscription, byte>> subscriptions = new();
    private readonly Lock gate = new();

    /// <summary>Opens a subscription for one stream, or returns null when the user already has the maximum open here.</summary>
    public RiderLiveSubscription? TryOpen(Guid riderId, Guid userId)
    {
        lock (gate)
        {
            var open = subscriptions.Values.Sum(set => set.Keys.Count(s => s.UserId == userId));
            if (open >= options.Value.MaxStreamsPerUser) return null;
            var subscription = new RiderLiveSubscription(this, riderId, userId);
            subscriptions.GetOrAdd(riderId, _ => new()).TryAdd(subscription, 0);
            return subscription;
        }
    }

    internal void Close(RiderLiveSubscription subscription)
    {
        lock (gate)
        {
            if (!subscriptions.TryGetValue(subscription.RiderId, out var set)) return;
            set.TryRemove(subscription, out _);
            if (set.IsEmpty) subscriptions.TryRemove(subscription.RiderId, out _);
        }
    }

    /// <summary>Wakes every stream of the hinted rider on this replica.</summary>
    public void Deliver(RiderLiveHint hint)
    {
        if (!subscriptions.TryGetValue(hint.RiderId, out var set)) return;
        foreach (var subscription in set.Keys) subscription.Wake();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var subscription = await hints.SubscribeAsync(Deliver, stoppingToken);
                logger.LogInformation("Subscribed to live rider hints");
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Could not subscribe to live rider hints; retrying in {Delay}", delay);
                try { await Task.Delay(delay, stoppingToken); }
                catch (OperationCanceledException) { return; }
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, TimeSpan.FromMinutes(1).Ticks));
            }
        }
    }
}

/// <summary>One open stream's registration with the <see cref="RiderLiveBroker"/>.</summary>
public sealed class RiderLiveSubscription(RiderLiveBroker broker, Guid riderId, Guid userId) : IDisposable
{
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true
    });

    public Guid RiderId { get; } = riderId;
    public Guid UserId { get; } = userId;

    internal void Wake() => wake.Writer.TryWrite(true);

    /// <summary>Waits for a hint, returning false when <paramref name="timeout"/> passes first.</summary>
    public async Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (wake.Reader.TryRead(out _)) return true;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(timeout);
        try
        {
            await wake.Reader.WaitToReadAsync(timer.Token);
            return wake.Reader.TryRead(out _);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Dispose() => broker.Close(this);
}

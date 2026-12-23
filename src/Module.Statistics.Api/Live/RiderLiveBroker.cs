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
public sealed class RiderLiveBroker(IRiderLiveHints hints, FacilityLiveFeeds facilities, IOptions<RiderLiveOptions> options, ILogger<RiderLiveBroker> logger)
    : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<RiderLiveSubscription, byte>> subscriptions = new();
    private readonly Lock gate = new();

    private readonly HashSet<RiderLiveSubscription> open = [];

    /// <summary>
    /// Opens a subscription for one stream over <paramref name="riderIds"/>, or returns null when the user already has
    /// the maximum of that kind open here: <see cref="RiderLiveOptions.MaxStreamsPerUser"/> own streams, or
    /// <see cref="RiderLiveOptions.MaxCoachStreamsPerUser"/> coach streams (one rider or a squad).
    /// </summary>
    public RiderLiveSubscription? TryOpen(IReadOnlyCollection<Guid> riderIds, Guid userId, bool coach = false)
    {
        lock (gate)
        {
            var limit = coach ? options.Value.MaxCoachStreamsPerUser : options.Value.MaxStreamsPerUser;
            if (open.Count(s => s.UserId == userId && s.Coach == coach) >= limit) return null;
            var subscription = new RiderLiveSubscription(this, riderIds.Distinct().ToArray(), userId, coach);
            open.Add(subscription);
            foreach (var rider in subscription.RiderIds) subscriptions.GetOrAdd(rider, _ => new()).TryAdd(subscription, 0);
            return subscription;
        }
    }

    /// <summary>Opens a subscription for the signed-in rider's own stream.</summary>
    public RiderLiveSubscription? TryOpen(Guid riderId, Guid userId) => TryOpen([riderId], userId);

    internal void Close(RiderLiveSubscription subscription)
    {
        lock (gate)
        {
            if (!open.Remove(subscription)) return;
            foreach (var rider in subscription.RiderIds)
            {
                if (!subscriptions.TryGetValue(rider, out var set)) continue;
                set.TryRemove(subscription, out _);
                if (set.IsEmpty) subscriptions.TryRemove(rider, out _);
            }
        }
    }

    /// <summary>Wakes every stream of the hinted rider on this replica, and the live feed of the facility they rode at.</summary>
    public void Deliver(RiderLiveHint hint)
    {
        facilities.Deliver(hint);
        if (!subscriptions.TryGetValue(hint.RiderId, out var set)) return;
        foreach (var subscription in set.Keys) subscription.Wake(hint.RiderId);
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

/// <summary>One open stream's registration with the <see cref="RiderLiveBroker"/>: its riders, and which of them were
/// hinted since the stream last asked.</summary>
public sealed class RiderLiveSubscription(RiderLiveBroker broker, IReadOnlyList<Guid> riderIds, Guid userId, bool coach) : IDisposable
{
    private readonly ConcurrentDictionary<Guid, byte> hinted = new();

    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true
    });

    public IReadOnlyList<Guid> RiderIds { get; } = riderIds;
    public Guid UserId { get; } = userId;
    public bool Coach { get; } = coach;

    internal void Wake(Guid riderId)
    {
        hinted[riderId] = 0;
        wake.Writer.TryWrite(true);
    }

    /// <summary>The riders hinted since the last call, clearing the set.</summary>
    public IReadOnlyList<Guid> TakeHinted()
    {
        var riders = new List<Guid>();
        foreach (var rider in hinted.Keys)
            if (hinted.TryRemove(rider, out _)) riders.Add(rider);
        return riders;
    }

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

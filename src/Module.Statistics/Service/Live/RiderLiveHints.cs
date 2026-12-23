using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace VeloTime.Module.Statistics.Service.Live;

/// <summary>
/// A hint that a rider's recent riding data changed (docs/live-rider-feed-plan.md "Change hint"). It carries no
/// data: open live streams re-read the rider's live session and diff it, so a lost hint costs one refresh and never
/// data. <paramref name="LatestPassingUtc"/> is the latest passing time in the recomputed range.
/// <paramref name="FacilityId"/> is where it was, for the facility live feeds; null from processors before 2.16.
/// </summary>
public sealed record RiderLiveHint(Guid RiderId, DateTime LatestPassingUtc, Guid? FacilityId = null);

/// <summary>Fire-and-forget fan-out of <see cref="RiderLiveHint"/>s from the recompute worker to the API replicas.</summary>
public interface IRiderLiveHints
{
    /// <summary>Publishes the hints. Never throws for a transport failure; failures are logged and counted.</summary>
    Task PublishAsync(IReadOnlyCollection<RiderLiveHint> hints, CancellationToken cancellationToken);

    /// <summary>Subscribes the handler to every hint published from now on. Dispose the result to unsubscribe.</summary>
    Task<IAsyncDisposable> SubscribeAsync(Action<RiderLiveHint> handler, CancellationToken cancellationToken);
}

/// <summary>
/// Valkey pub/sub transport for live hints, on the shared <c>cache</c> connection. The connection is resolved on first
/// use, so hosts without one (build-time OpenAPI generation) still start.
/// </summary>
public sealed class ValkeyRiderLiveHints(IServiceProvider services, Metrics metrics, ILogger<ValkeyRiderLiveHints> logger,
    TimeProvider? timeProvider = null) : IRiderLiveHints
{
    public static readonly RedisChannel Channel = RedisChannel.Literal("velotime:statistics:live");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    private ISubscriber Subscriber() => services.GetRequiredService<IConnectionMultiplexer>().GetSubscriber();

    public async Task PublishAsync(IReadOnlyCollection<RiderLiveHint> hints, CancellationToken cancellationToken)
    {
        if (hints.Count == 0) return;
        foreach (var hint in hints)
        {
            try
            {
                await Subscriber().PublishAsync(Channel, JsonSerializer.Serialize(hint, Json));
                metrics.LiveHintPublished(true, (time.GetUtcNow().UtcDateTime - hint.LatestPassingUtc).TotalSeconds);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                metrics.LiveHintPublished(false, null);
                logger.LogWarning(exception, "Could not publish the live hint for rider {RiderId}; open streams catch up on their next refresh",
                    hint.RiderId);
            }
        }
    }

    public async Task<IAsyncDisposable> SubscribeAsync(Action<RiderLiveHint> handler, CancellationToken cancellationToken)
    {
        var subscriber = Subscriber();
        Action<RedisChannel, RedisValue> callback = (_, value) =>
        {
            RiderLiveHint? hint;
            try { hint = JsonSerializer.Deserialize<RiderLiveHint>(value.ToString(), Json); }
            catch (JsonException exception)
            {
                logger.LogWarning(exception, "Ignoring a malformed live hint");
                return;
            }
            if (hint is not null && hint.RiderId != Guid.Empty) handler(hint);
        };
        await subscriber.SubscribeAsync(Channel, callback);
        return new Subscription(subscriber, callback);
    }

    private sealed class Subscription(ISubscriber subscriber, Action<RedisChannel, RedisValue> callback) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await subscriber.UnsubscribeAsync(Channel, callback);
    }
}

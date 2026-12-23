using System.Net.ServerSentEvents;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// The facility live feeds of this replica (docs/live-rider-feed-plan.md "Facility stream"). A facility has one feed
/// while anyone watches it: the feed reads the database and every viewer gets the same events, so the cost follows
/// the number of facilities watched, not the number of viewers. The feed knows nothing about its viewers' access; each
/// stream checks the facility's subscription and live timing switch for its own caller.
/// </summary>
public sealed class FacilityLiveFeeds(IServiceScopeFactory scopes, IOptions<RiderLiveOptions> options, IOptions<JsonOptions> json,
    TimeProvider time, ILogger<FacilityLiveFeeds> logger) : IDisposable
{
    // Fields, so the nested feeds can reach them.
    private readonly IServiceScopeFactory scopes = scopes;
    private readonly IOptions<RiderLiveOptions> options = options;
    private readonly IOptions<JsonOptions> json = json;
    private readonly TimeProvider time = time;
    private readonly ILogger<FacilityLiveFeeds> logger = logger;
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Feed> feeds = [];
    private readonly HashSet<FacilityLiveViewer> open = [];

    /// <summary>
    /// Opens one viewer's stream, or returns null when <paramref name="address"/> or the whole replica has its maximum
    /// open (<see cref="RiderLiveOptions.MaxFacilityStreamsPerAddress"/>, <see cref="RiderLiveOptions.MaxFacilityStreams"/>).
    /// </summary>
    public FacilityLiveViewer? TryOpen(Guid facilityId, string address)
    {
        lock (gate)
        {
            if (open.Count >= options.Value.MaxFacilityStreams
                || open.Count(v => v.Address == address) >= options.Value.MaxFacilityStreamsPerAddress) return null;
            var viewer = new FacilityLiveViewer(this, facilityId, address);
            open.Add(viewer);
            if (!feeds.TryGetValue(facilityId, out var feed))
            {
                feeds[facilityId] = feed = new Feed(facilityId, this);
                feed.Start();
            }
            feed.Join(viewer);
            return viewer;
        }
    }

    internal void Close(FacilityLiveViewer viewer)
    {
        lock (gate)
        {
            if (!open.Remove(viewer) || !feeds.TryGetValue(viewer.FacilityId, out var feed)) return;
            if (feed.Leave(viewer) > 0) return;
            feeds.Remove(viewer.FacilityId);
            feed.Stop();
        }
    }

    /// <summary>Wakes the hinted facility's feed; a hint without a facility (sent by an older processor) wakes them all.</summary>
    public void Deliver(RiderLiveHint hint)
    {
        lock (gate)
        {
            if (hint.FacilityId is not { } facility)
                foreach (var feed in feeds.Values) feed.Wake();
            else if (feeds.TryGetValue(facility, out var feed)) feed.Wake();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            foreach (var feed in feeds.Values) feed.Stop();
            feeds.Clear();
        }
    }

    private sealed class Feed(Guid facilityId, FacilityLiveFeeds owner)
    {
        private readonly Lock sync = new();
        private readonly HashSet<FacilityLiveViewer> viewers = [];
        private readonly FacilityLiveState state = new(owner.json.Value.SerializerOptions);
        private readonly CancellationTokenSource stop = new();
        private readonly Channel<bool> wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true
        });

        public void Start()
        {
            // The feed outlives the request that started it, so it must not carry that request's user or trace.
            using (ExecutionContext.SuppressFlow()) _ = Task.Run(RunAsync);
        }

        public void Stop() => stop.Cancel();

        public void Wake() => wake.Writer.TryWrite(true);

        public void Join(FacilityLiveViewer viewer)
        {
            lock (sync)
            {
                viewers.Add(viewer);
                // Before the first read there is no snapshot yet; that read sends it.
                if (state.Snapshot() is { } snapshot) viewer.Send([snapshot]);
            }
        }

        /// <summary>Returns the number of viewers left.</summary>
        public int Leave(FacilityLiveViewer viewer)
        {
            lock (sync)
            {
                viewers.Remove(viewer);
                return viewers.Count;
            }
        }

        private async Task RunAsync()
        {
            var settings = owner.options.Value;
            try
            {
                while (true)
                {
                    try
                    {
                        await ReadAsync(stop.Token);
                    }
                    catch (Exception exception) when (!stop.IsCancellationRequested)
                    {
                        owner.logger.LogWarning(exception, "Could not read the live feed of facility {FacilityId}; its viewers catch up on the next read",
                            facilityId);
                    }
                    // At most one read per delay, however many riders pass.
                    await Task.Delay(settings.FacilityReadDelay, owner.time, stop.Token);
                    await WaitAsync(settings.FacilityRefreshInterval);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // The last viewer left, or the API is stopping.
            }
        }

        /// <summary>Waits for a hint, or until the periodic refresh, which also notices riders who left the track.</summary>
        private async Task WaitAsync(TimeSpan timeout)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timer.CancelAfter(timeout);
            try { await wake.Reader.ReadAsync(timer.Token); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        }

        private async Task ReadAsync(CancellationToken cancellationToken)
        {
            await using var scope = owner.scopes.CreateAsyncScope();
            var official = await scope.ServiceProvider.GetRequiredService<OfficialStartGate>().AtAsync(facilityId, cancellationToken);
            var read = await FacilityLiveReader.ReadAsync(scope.ServiceProvider.GetRequiredService<StatisticsDbContext>(), facilityId,
                owner.time.GetUtcNow().UtcDateTime, official, cancellationToken);
            lock (sync)
            {
                var first = state.Snapshot() is null;
                var events = state.Apply(read);
                if (first) events = [state.Snapshot()!.Value];
                if (events.Count == 0) return;
                foreach (var viewer in viewers) viewer.Send(events);
            }
        }
    }
}

/// <summary>One open facility stream: the batches of events its feed has sent and it has not yet written.</summary>
public sealed class FacilityLiveViewer(FacilityLiveFeeds feeds, Guid facilityId, string address) : IDisposable
{
    /// <summary>Batches a slow client may fall behind before its stream ends; it gets a fresh snapshot when it reconnects.</summary>
    internal const int MaxPending = 64;

    private readonly Channel<IReadOnlyList<SseItem<string>>> pending =
        Channel.CreateBounded<IReadOnlyList<SseItem<string>>>(new BoundedChannelOptions(MaxPending) { SingleReader = true });

    public Guid FacilityId { get; } = facilityId;
    public string Address { get; } = address;

    internal void Send(IReadOnlyList<SseItem<string>> events)
    {
        if (!pending.Writer.TryWrite(events)) pending.Writer.TryComplete();
    }

    /// <summary>The next batch; empty when <paramref name="timeout"/> passes first, null when the client fell too far behind.</summary>
    public async Task<IReadOnlyList<SseItem<string>>?> NextAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (pending.Reader.TryRead(out var ready)) return ready;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(timeout);
        try
        {
            return await pending.Reader.WaitToReadAsync(timer.Token) && pending.Reader.TryRead(out var batch) ? batch : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }

    public void Dispose() => feeds.Close(this);
}

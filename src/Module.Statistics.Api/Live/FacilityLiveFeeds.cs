using System.Net.ServerSentEvents;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// The facility live feeds of this replica (docs/live-rider-feed-plan.md "Facility stream"). A facility has one feed
/// while anyone watches it: the feed reads the database and every viewer gets the same events, so the cost follows
/// the number of facilities watched, not the number of viewers. A feed without viewers stops reading, but stays for one
/// refresh interval, so that opening and closing streams cannot make it read more often. The feed knows nothing about its viewers' access; each
/// stream checks the facility's subscription and live timing switch for its own caller.
/// </summary>
public sealed class FacilityLiveFeeds(IServiceScopeFactory scopes, IOptions<RiderLiveOptions> options, IOptions<JsonOptions> json,
    TimeProvider time, ILogger<FacilityLiveFeeds> logger) : IDisposable
{
    private static readonly TimeSpan LapItemLifetime = TimeSpan.FromMinutes(1);

    /// <summary>How long a read waits for the lap item: well within the WebUI relay's wait for a first snapshot.</summary>
    internal static readonly TimeSpan LapItemWait = TimeSpan.FromSeconds(2);

    // Fields, so the nested feeds can reach them.
    private readonly IServiceScopeFactory scopes = scopes;
    private readonly IOptions<RiderLiveOptions> options = options;
    private readonly IOptions<JsonOptions> json = json;
    private readonly TimeProvider time = time;
    private readonly ILogger<FacilityLiveFeeds> logger = logger;
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Feed> feeds = [];
    private readonly HashSet<FacilityLiveViewer> open = [];

    /// <summary>Open streams on this replica.</summary>
    internal int OpenStreams
    {
        get { lock (gate) return open.Count; }
    }

    /// <summary>Feeds kept on this replica, including any without viewers that have not been dropped yet.</summary>
    internal int RunningFeeds
    {
        get { lock (gate) return feeds.Count; }
    }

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
            if (open.Remove(viewer) && feeds.TryGetValue(viewer.FacilityId, out var feed)) feed.Leave(viewer);
        }
    }

    /// <summary>Drops a feed that has been without viewers for a while; false when someone joined meanwhile.</summary>
    private bool Retire(Feed feed)
    {
        lock (gate)
        {
            if (feed.HasViewers) return false;
            feeds.Remove(feed.FacilityId);
            return true;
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
        Feed[] running;
        lock (gate)
        {
            running = [.. feeds.Values];
            feeds.Clear();
        }
        // Outside the lock: cancelling a running query calls the database.
        foreach (var feed in running) feed.Stop();
    }

    private sealed class Feed(Guid facilityId, FacilityLiveFeeds owner)
    {
        private readonly Lock sync = new();
        // Each viewer, and whether it has its snapshot.
        private readonly Dictionary<FacilityLiveViewer, bool> viewers = [];
        private DateTimeOffset emptySince;
        private readonly FacilityLiveState state = new(owner.json.Value.SerializerOptions);
        private readonly FacilityLiveLapCounts lapCounts = new();
        private Guid? lapItem;
        private DateTimeOffset? lapItemReadAt;
        private readonly CancellationTokenSource stop = new();
        private readonly Channel<bool> wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true
        });

        public Guid FacilityId { get; } = facilityId;

        public bool HasViewers
        {
            get { lock (sync) return viewers.Count > 0; }
        }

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
                // The state is current only while a viewer who has it watches; otherwise the next read sends the snapshot,
                // also to those who join before that read is done.
                var snapshot = viewers.ContainsValue(true) ? state.Snapshot() : null;
                viewers[viewer] = snapshot is not null;
                if (snapshot is { } current) viewer.Send([current]);
                else Wake();
            }
        }

        public void Leave(FacilityLiveViewer viewer)
        {
            lock (sync)
            {
                if (viewers.Remove(viewer) && viewers.Count == 0) emptySince = owner.time.GetUtcNow();
            }
        }

        private async Task RunAsync()
        {
            var settings = owner.options.Value;
            try
            {
                while (true)
                {
                    // Also before the first read: the viewer who started the feed wakes it when joining, and a read made
                    // without taking that wake-up would be followed by a needless second one.
                    do
                    {
                        await WaitAsync(settings.FacilityRefreshInterval);
                        if (IdleFor(settings.FacilityRefreshInterval) && owner.Retire(this)) return;
                    } while (!HasViewers);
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
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // The API is stopping.
            }
        }

        private bool IdleFor(TimeSpan interval)
        {
            lock (sync) return viewers.Count == 0 && owner.time.GetUtcNow() - emptySince >= interval;
        }

        /// <summary>Waits for a hint or a new viewer, or until the periodic refresh, which also notices riders who left the track.</summary>
        private async Task WaitAsync(TimeSpan timeout)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timer.CancelAfter(timeout);
            try { await wake.Reader.ReadAsync(timer.Token); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        }

        /// <summary>
        /// The facility's lap item, looked up once a minute, also when Facilities did not answer. The riders wait for it at
        /// most <see cref="LapItemWait"/>. The last one known is kept; before that, riders have no lap count.
        /// </summary>
        private async Task<Guid?> LapItemAsync(FacilityLaps laps, CancellationToken cancellationToken)
        {
            if (lapItemReadAt is { } readAt && owner.time.GetUtcNow() - readAt < LapItemLifetime) return lapItem;
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bounded.CancelAfter(LapItemWait);
            try
            {
                lapItem = (await laps.ResolveAsync([FacilityId], bounded.Token))?.Id;
            }
            // Once its token is cancelled, ResolveAsync passes on whatever the wait ended with.
            catch (Exception exception) when (exception is FacilityLapsUnavailableException
                || (bounded.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
            {
                owner.logger.LogWarning(exception, "The live feed of facility {FacilityId} could not read the facility's lap", FacilityId);
            }
            lapItemReadAt = owner.time.GetUtcNow();
            return lapItem;
        }

        private async Task ReadAsync(CancellationToken cancellationToken)
        {
            await using var scope = owner.scopes.CreateAsyncScope();
            var official = await scope.ServiceProvider.GetRequiredService<OfficialStartGate>().AtAsync(facilityId, cancellationToken);
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var key = await scope.ServiceProvider.GetRequiredService<StatisticsKeyCache>().FacilityKeyAsync(storage, facilityId, cancellationToken);
            var read = await FacilityLiveReader.ReadAsync(storage, facilityId, key,
                owner.time.GetUtcNow().UtcDateTime, official,
                await LapItemAsync(scope.ServiceProvider.GetRequiredService<FacilityLaps>(), cancellationToken), lapCounts, cancellationToken);
            lock (sync)
            {
                var events = state.Apply(read);
                foreach (var viewer in viewers.Where(v => v.Value && events.Count > 0)) viewer.Key.Send(events);
                var waiting = viewers.Where(v => !v.Value).Select(v => v.Key).ToList();
                if (waiting.Count == 0) return;
                IReadOnlyList<SseItem<string>> snapshot = [state.Snapshot()!.Value];
                foreach (var viewer in waiting)
                {
                    viewer.Send(snapshot);
                    viewers[viewer] = true;
                }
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

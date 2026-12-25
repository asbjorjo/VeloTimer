using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Settings of the facility live streams this replica relays to browsers.</summary>
public sealed class FacilityLiveRelayOptions
{
    public const string Section = "FacilityLive";

    /// <summary>
    /// Streams one client address may hold open on this replica; more are refused with 429. Unset means no limit of its
    /// own: where the gateway does not see client addresses, everyone would share it. Clusters whose gateway does set it
    /// with the chart value <c>webui.live.maxStreamsPerAddress</c>. A track's screens and visitors often share one address,
    /// and one browser on the Facilities map can hold several streams, so not below about 100.
    /// </summary>
    [Range(1, 100_000)]
    public int? MaxStreamsPerAddress { get; set; }
}

/// <summary>
/// The facility live streams this replica relays to browsers (docs/live-rider-feed-plan.md "Facility stream",
/// api/rider-sessions-contract.md "Facility live stream"). While anyone watches a facility it holds one stream to the
/// Statistics API and sends its events to every browser, so screens and pages do not use up that API's stream limit. It
/// keeps what is on track now, so a browser that joins starts with a snapshot like on a stream of its own. The upstream
/// request is anonymous: everyone sees what the public sees.
/// </summary>
public sealed class FacilityLiveRelay(IHttpClientFactory clients, TimeProvider time, IOptions<FacilityLiveRelayOptions> options,
    ILogger<FacilityLiveRelay> logger) : IDisposable
{
    public const string HttpClientName = "statistics-facility-live";
    /// <summary>Browsers this replica serves at once, over all facilities.</summary>
    internal const int MaxViewers = 1000;
    /// <summary>How long a new browser waits for its first snapshot.</summary>
    internal static readonly TimeSpan SnapshotTimeout = TimeSpan.FromSeconds(10);
    /// <summary>The upstream sends a heartbeat every 15 s; without any event for this long it is taken as lost.</summary>
    internal static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(45);
    /// <summary>How old a snapshot may be when the next browser gets it too. Short, as browsers set their clock by it.</summary>
    internal static readonly TimeSpan SharedSnapshotAge = TimeSpan.FromMilliseconds(250);
    internal static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(30);

    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Feed> feeds = [];
    private readonly Dictionary<IPAddress, int> openByAddress = [];
    private int open;
    private bool disposed;

    /// <summary>Facilities with an upstream stream now.</summary>
    internal int RunningFeeds { get { lock (gate) return feeds.Count; } }

    /// <summary>
    /// Opens the stream of one browser at <paramref name="address"/>, whose first event is a snapshot. Throws <see cref="HttpRequestException"/> with the
    /// status to answer when there is none: 402 or 403 as the Statistics API refused, 429 at <see cref="MaxViewers"/>
    /// or <see cref="FacilityLiveRelayOptions.MaxStreamsPerAddress"/>, and 503 when no snapshot came in time.
    /// </summary>
    public async Task<FacilityLiveSubscription> OpenAsync(Guid facilityId, IPAddress address, CancellationToken cancellationToken)
    {
        FacilityLiveSubscription viewer;
        lock (gate)
        {
            if (disposed) throw Refused(HttpStatusCode.ServiceUnavailable);
            var mine = openByAddress.GetValueOrDefault(address);
            if (open >= MaxViewers || mine >= options.Value.MaxStreamsPerAddress) throw Refused(HttpStatusCode.TooManyRequests);
            open++;
            openByAddress[address] = mine + 1;
            viewer = new(this, facilityId, address);
            if (!feeds.TryGetValue(facilityId, out var feed))
            {
                feeds[facilityId] = feed = new Feed();
                var started = feed;
                // The feed outlives the request that started it, so it must not carry that request's user or trace.
                using (ExecutionContext.SuppressFlow()) _ = Task.Run(() => RunAsync(facilityId, started));
            }
            feed.Viewers.Add(viewer);
            if (feed.Snapshot(time.GetUtcNow()) is { } snapshot) viewer.Send(snapshot);
        }
        try
        {
            using var patience = new CancellationTokenSource(SnapshotTimeout, time);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, patience.Token);
            try
            {
                if (await viewer.Events.WaitToReadAsync(timer.Token)) return viewer;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            throw Refused(viewer.RefusedWith ?? HttpStatusCode.ServiceUnavailable);
        }
        catch
        {
            viewer.Dispose();
            throw;
        }
    }

    internal void Close(FacilityLiveSubscription viewer)
    {
        Feed? idle = null;
        lock (gate)
        {
            open--;
            if (--openByAddress[viewer.Address] == 0) openByAddress.Remove(viewer.Address);
            if (!feeds.TryGetValue(viewer.FacilityId, out var feed) || !feed.Viewers.Remove(viewer) || feed.Viewers.Count > 0) return;
            feeds.Remove(viewer.FacilityId);
            idle = feed;
        }
        idle.Stop.Cancel();
    }

    public void Dispose()
    {
        Feed[] running;
        lock (gate)
        {
            disposed = true;
            running = [.. feeds.Values];
            feeds.Clear();
            foreach (var feed in running) feed.End(null);
        }
        foreach (var feed in running) feed.Stop.Cancel();
    }

    /// <summary>Follows the upstream stream, and opens it again when it ends, until nobody watches or it is refused.</summary>
    private async Task RunAsync(Guid facilityId, Feed feed)
    {
        var failures = 0;
        var stop = feed.Stop.Token;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var silence = CancellationTokenSource.CreateLinkedTokenSource(stop);
                silence.CancelAfter(SilenceTimeout);
                var events = await RiderLiveSse.OpenAsync(clients.CreateClient(HttpClientName),
                    RiderLiveSse.Request($"api/statistics/public/facilities/{facilityId:D}/live"), silence.Token);
                await foreach (var item in events.WithCancellation(silence.Token))
                {
                    silence.CancelAfter(SilenceTimeout);
                    lock (gate) feed.Apply(item, time.GetUtcNow());
                    // Only now: an event the relay cannot read must keep the retries backing off.
                    failures = 0;
                }
            }
            catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden)
            {
                // The facility shows no live times. Browsers ask again on their own schedule.
                lock (gate)
                {
                    if (feeds.GetValueOrDefault(facilityId) == feed) feeds.Remove(facilityId);
                    feed.End(exception.StatusCode);
                }
                return;
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                failures++;
                logger.LogWarning(exception, "The live stream of facility {FacilityId} was interrupted; opening it again", facilityId);
            }
            // What was on track is no longer followed: whoever joins now waits for the next snapshot.
            lock (gate) feed.Forget();
            var delay = TimeSpan.FromSeconds(Math.Min(Math.Pow(2, Math.Min(failures, 10)), MaximumRetryDelay.TotalSeconds));
            try { await Task.Delay(delay, time, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static HttpRequestException Refused(HttpStatusCode status) =>
        new($"The facility live stream was refused ({(int)status}).", null, status);

    /// <summary>One facility's viewers and what its stream last said. Used under the relay's lock.</summary>
    private sealed class Feed
    {
        public HashSet<FacilityLiveSubscription> Viewers { get; } = [];
        // Not disposed: the running stream still reads the token after the last viewer left.
        public CancellationTokenSource Stop { get; } = new();
        private FacilityLiveRelayState? state;
        private (RiderLiveMessage Message, DateTimeOffset At)? shared;

        /// <summary>What is on track now, for a new browser. Browsers that join within <see cref="SharedSnapshotAge"/> of each other get the same one.</summary>
        public RiderLiveMessage? Snapshot(DateTimeOffset now)
        {
            if (state is null) return null;
            if (shared is { } recent && now - recent.At < SharedSnapshotAge) return recent.Message;
            var message = state.Snapshot(now);
            shared = (message, now);
            return message;
        }

        public void Apply(RiderLiveMessage item, DateTimeOffset now)
        {
            if (item.EventType == FacilityLiveEvents.Snapshot)
            {
                Forget();
                state = FacilityLiveRelayState.From(item);
                // The upstream's asOfUtc is when it last read, up to 15 s ago, and browsers set their clock by it.
                item = Snapshot(now)!;
            }
            else if (state is null) return;
            else if (item.EventType != FacilityLiveEvents.Heartbeat)
            {
                shared = null;
                state.Apply(item);
            }
            foreach (var viewer in Viewers) viewer.Send(item);
        }

        public void Forget()
        {
            state = null;
            shared = null;
        }

        public void End(HttpStatusCode? status)
        {
            foreach (var viewer in Viewers) viewer.End(status);
            Viewers.Clear();
        }
    }
}

/// <summary>One browser on a facility's live stream. Dispose it to leave.</summary>
public sealed class FacilityLiveSubscription(FacilityLiveRelay relay, Guid facilityId, IPAddress address) : IDisposable
{
    /// <summary>Events a slow browser may fall behind before its stream ends; it gets a fresh snapshot when it reconnects.</summary>
    internal const int MaxPending = 512;

    private readonly Channel<RiderLiveMessage> pending =
        Channel.CreateBounded<RiderLiveMessage>(new BoundedChannelOptions(MaxPending) { SingleReader = true });
    private int closed;

    public Guid FacilityId { get; } = facilityId;
    internal IPAddress Address { get; } = address;
    /// <summary>The events, the first one a snapshot. Ends when the facility stops showing live times or the browser falls behind.</summary>
    public ChannelReader<RiderLiveMessage> Events => pending.Reader;
    internal HttpStatusCode? RefusedWith { get; private set; }

    internal void Send(RiderLiveMessage item)
    {
        if (!pending.Writer.TryWrite(item)) pending.Writer.TryComplete();
    }

    internal void End(HttpStatusCode? status)
    {
        RefusedWith = status;
        pending.Writer.TryComplete();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) == 0) relay.Close(this);
    }
}

/// <summary>What is on track at a facility, kept from the events of its stream. Not thread-safe.</summary>
internal sealed class FacilityLiveRelayState
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Guid facilityId;
    private readonly TimeSpan window;
    private readonly Dictionary<Guid, FacilityLiveRiderDTO> riders;
    private readonly Dictionary<Guid, FacilityLiveSampleDTO> samples;
    private readonly Dictionary<Guid, FacilityLiveEntryDTO> entries;

    private FacilityLiveRelayState(FacilityLiveSnapshotDTO snapshot)
    {
        facilityId = snapshot.FacilityId;
        window = snapshot.Window;
        riders = snapshot.Riders.ToDictionary(rider => rider.SessionId);
        samples = snapshot.Samples.ToDictionary(sample => sample.Id);
        entries = snapshot.Entries.ToDictionary(entry => entry.Id);
    }

    public static FacilityLiveRelayState From(RiderLiveMessage snapshot) => new(Read<FacilityLiveSnapshotDTO>(snapshot));

    public void Apply(RiderLiveMessage item)
    {
        switch (item.EventType)
        {
            case FacilityLiveEvents.Rider:
                var rider = Read<FacilityLiveRiderDTO>(item);
                riders[rider.SessionId] = rider;
                break;
            case FacilityLiveEvents.Left:
                var left = Read<FacilityLiveRiderLeftDTO>(item).SessionId;
                riders.Remove(left);
                Remove(samples, sample => sample.SessionId == left);
                Remove(entries, entry => entry.SessionId == left);
                break;
            case FacilityLiveEvents.Sample:
                var sample = Read<FacilityLiveSampleDTO>(item);
                samples[sample.Id] = sample;
                Prune(sample.TimeEnd);
                break;
            case FacilityLiveEvents.Entry:
                var entry = Read<FacilityLiveEntryDTO>(item);
                entries[entry.Id] = entry;
                break;
            case FacilityLiveEvents.Revised:
                var revised = Read<FacilityLiveRevisedDTO>(item);
                foreach (var id in revised.RemovedSampleIds) samples.Remove(id);
                foreach (var id in revised.RemovedEntryIds) entries.Remove(id);
                break;
        }
    }

    /// <summary>The state as the snapshot event a new client starts with.</summary>
    public RiderLiveMessage Snapshot(DateTimeOffset now)
    {
        Prune(now);
        return new(FacilityLiveEvents.Snapshot, JsonSerializer.Serialize(new FacilityLiveSnapshotDTO(facilityId, now, window,
            [.. riders.Values.OrderBy(rider => rider.TimeStart)], [.. samples.Values.OrderBy(sample => sample.TimeEnd)],
            [.. entries.Values.OrderBy(entry => entry.TimeEnd)]), Json));
    }

    /// <summary>Drops rows that ended more than the window ago, as the stream's contract allows.</summary>
    private void Prune(DateTimeOffset now)
    {
        Remove(samples, sample => sample.TimeEnd < now - window);
        Remove(entries, entry => entry.TimeEnd < now - window);
    }

    private static void Remove<T>(Dictionary<Guid, T> rows, Func<T, bool> drop)
    {
        foreach (var id in rows.Where(row => drop(row.Value)).Select(row => row.Key).ToArray()) rows.Remove(id);
    }

    private static T Read<T>(RiderLiveMessage item) =>
        JsonSerializer.Deserialize<T>(item.Data, Json) ?? throw new JsonException($"The {item.EventType} event has no data.");
}

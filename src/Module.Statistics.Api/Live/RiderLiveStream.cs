using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// One live stream over one rider, or several on a coach's squad stream (docs/live-rider-feed-plan.md "Stream"). It
/// re-reads a rider's live session on every hint for that rider (and all of them every
/// <see cref="RiderLiveOptions.RefreshInterval"/>), diffs it against what this stream already sent and emits only the
/// difference, so hints never carry data and a lost hint costs one refresh. A session with a new id starts over for
/// that rider: the client drops what it holds for the old one.
/// </summary>
/// <param name="stillAllowed">Coach streams: re-checks the caller's grants every
/// <see cref="RiderLiveOptions.GrantRecheckInterval"/>; the stream ends when it returns false.</param>
/// <param name="scope">The facilities whose sessions may be shown, read again on every refresh so a facility switched off
/// drops out of the stream (its session reads as ended, or as live timing off) and one switched on appears.</param>
internal sealed class RiderLiveStream(
    StatisticsDbContext storage,
    Func<CancellationToken, Task<LiveScope>> scope,
    IReadOnlyList<Guid> riders,
    RiderLiveSubscription subscription,
    RiderLiveOptions options,
    JsonSerializerOptions json,
    Metrics metrics,
    TimeProvider time,
    Func<CancellationToken, Task<bool>>? stillAllowed = null)
{
    private readonly Dictionary<Guid, RiderState> states = riders.Distinct().ToDictionary(r => r, r => new RiderState(r));

    /// <param name="resumeAfter">The Last-Event-ID the client reconnected with: rows ending at or before it were
    /// already delivered and are not sent again unless they change.</param>
    public async IAsyncEnumerable<SseItem<string>> RunAsync(DateTimeOffset? resumeAfter,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        metrics.LiveStreamOpened();
        try
        {
            var deadline = time.GetUtcNow() + options.MaxStreamDuration;
            var events = await RefreshAsync(states.Keys, resumeAfter, cancellationToken);
            foreach (var item in events) yield return item;
            var lastRefresh = time.GetUtcNow();
            var lastCheck = time.GetUtcNow();
            while (time.GetUtcNow() < deadline)
            {
                var wait = options.HeartbeatInterval;
                if (stillAllowed is not null)
                {
                    var untilCheck = lastCheck + options.GrantRecheckInterval - time.GetUtcNow();
                    if (untilCheck < wait) wait = untilCheck > TimeSpan.Zero ? untilCheck : TimeSpan.Zero;
                }
                var hinted = await subscription.WaitAsync(wait, cancellationToken);
                if (stillAllowed is not null && time.GetUtcNow() - lastCheck >= options.GrantRecheckInterval)
                {
                    if (!await stillAllowed(cancellationToken)) yield break;
                    lastCheck = time.GetUtcNow();
                }
                if (hinted && options.CoalesceDelay > TimeSpan.Zero)
                    await Task.Delay(options.CoalesceDelay, time, cancellationToken);
                events = [];
                if (time.GetUtcNow() - lastRefresh >= options.RefreshInterval)
                {
                    subscription.TakeHinted();
                    events = await RefreshAsync(states.Keys, null, cancellationToken);
                    lastRefresh = time.GetUtcNow();
                }
                else if (hinted)
                {
                    events = await RefreshAsync(subscription.TakeHinted(), null, cancellationToken);
                }
                if (events.Count == 0 && !hinted)
                    events = [new SseItem<string>("{}", RiderLiveEvents.Heartbeat)];
                foreach (var item in events) yield return item;
            }
        }
        finally
        {
            subscription.Dispose();
            metrics.LiveStreamClosed();
        }
    }

    private async Task<List<SseItem<string>>> RefreshAsync(IEnumerable<Guid> refresh, DateTimeOffset? resumeAfter,
        CancellationToken cancellationToken)
    {
        storage.ChangeTracker.Clear();
        var now = time.GetUtcNow().UtcDateTime;
        var visible = await scope(cancellationToken);
        var events = new List<SseItem<string>>();
        // Changed rows of every rider in end-time order, so the last event id a client saw is a safe resume point.
        var changed = new List<(DateTimeOffset TimeEnd, SseItem<string> Item)>();
        foreach (var rider in refresh)
        {
            if (!states.TryGetValue(rider, out var state)) continue;
            var read = await RiderLiveReader.ReadAsync(storage, rider, visible, options.SessionGap, now, null, cancellationToken);
            var liveTimingOff = read.Block == RiderLiveBlock.LiveTimingOff ? read.FacilityId : null;
            state.Diff(read.Live, liveTimingOff, resumeAfter, json, events, changed);
        }
        events.AddRange(changed.OrderBy(c => c.TimeEnd).Select(c => c.Item));
        return events;
    }

    /// <summary>What this stream has sent for one rider.</summary>
    private sealed class RiderState(Guid rider)
    {
        private string? sentSession;
        private Guid? sessionId;
        private readonly Dictionary<Guid, RiderLiveSampleDTO> samples = [];
        private readonly Dictionary<Guid, RiderLiveEntryDTO> entries = [];

        public void Diff(RiderLiveSessionDTO? live, Guid? liveTimingOff, DateTimeOffset? resumeAfter, JsonSerializerOptions json,
            List<SseItem<string>> events, List<(DateTimeOffset TimeEnd, SseItem<string> Item)> changed)
        {
            var state = JsonSerializer.Serialize(new RiderLiveSessionStateDTO(rider, live?.Session, liveTimingOff), json);
            if (live?.Session.Id != sessionId)
            {
                samples.Clear();
                entries.Clear();
                sessionId = live?.Session.Id;
                if (live is not null && resumeAfter is { } after)
                {
                    // Reconnect: the client already holds what ended up to its last event.
                    foreach (var sample in live.Samples.Where(s => s.TimeEnd <= after)) samples[sample.Id] = sample;
                    foreach (var entry in live.Entries.Where(e => e.TimeEnd <= after)) entries[entry.Id] = entry;
                }
            }
            if (state != sentSession)
            {
                events.Add(new SseItem<string>(state, RiderLiveEvents.Session));
                sentSession = state;
            }
            if (live is null) return;

            var removedSamples = samples.Keys.Except(live.Samples.Select(s => s.Id)).ToList();
            var removedEntries = entries.Keys.Except(live.Entries.Select(e => e.Id)).ToList();
            if (removedSamples.Count > 0 || removedEntries.Count > 0)
            {
                foreach (var id in removedSamples) samples.Remove(id);
                foreach (var id in removedEntries) entries.Remove(id);
                events.Add(new SseItem<string>(JsonSerializer.Serialize(
                    new RiderLiveRevisedDTO(rider, removedSamples, removedEntries), json), RiderLiveEvents.Revised));
            }
            foreach (var sample in live.Samples)
            {
                if (samples.TryGetValue(sample.Id, out var sent) && sent == sample) continue;
                samples[sample.Id] = sample;
                changed.Add((sample.TimeEnd, Item(RiderLiveEvents.Sample, sample, sample.TimeEnd, json)));
            }
            foreach (var entry in live.Entries)
            {
                if (entries.TryGetValue(entry.Id, out var sent) && sent == entry) continue;
                entries[entry.Id] = entry;
                changed.Add((entry.TimeEnd, Item(RiderLiveEvents.Entry, entry, entry.TimeEnd, json)));
            }
        }

        private static SseItem<string> Item<T>(string type, T value, DateTimeOffset timeEnd, JsonSerializerOptions json) =>
            new(JsonSerializer.Serialize(value, json), type) { EventId = timeEnd.UtcDateTime.ToString("O") };
    }
}

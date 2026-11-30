using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// One live stream (docs/live-rider-feed-plan.md "Stream"). It re-reads the live session on every hint (and every
/// <see cref="RiderLiveOptions.RefreshInterval"/>), diffs it against what this stream already sent and emits only the
/// difference, so hints never carry data and a lost hint costs one refresh. A session with a new id starts over: the
/// client drops what it holds for the old one.
/// </summary>
internal sealed class RiderLiveStream(
    StatisticsDbContext storage,
    Guid rider,
    RiderLiveSubscription subscription,
    RiderLiveOptions options,
    JsonSerializerOptions json,
    Metrics metrics,
    TimeProvider time)
{
    private string? sentSession;
    private Guid? sessionId;
    private readonly Dictionary<Guid, RiderLiveSampleDTO> samples = [];
    private readonly Dictionary<Guid, RiderLiveEntryDTO> entries = [];

    /// <param name="resumeAfter">The Last-Event-ID the client reconnected with: rows ending at or before it were
    /// already delivered and are not sent again unless they change.</param>
    public async IAsyncEnumerable<SseItem<string>> RunAsync(DateTimeOffset? resumeAfter,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        metrics.LiveStreamOpened();
        try
        {
            var deadline = time.GetUtcNow() + options.MaxStreamDuration;
            var events = await RefreshAsync(resumeAfter, cancellationToken);
            foreach (var item in events) yield return item;
            var lastRefresh = time.GetUtcNow();
            while (time.GetUtcNow() < deadline)
            {
                var hinted = await subscription.WaitAsync(options.HeartbeatInterval, cancellationToken);
                if (hinted && options.CoalesceDelay > TimeSpan.Zero)
                    await Task.Delay(options.CoalesceDelay, time, cancellationToken);
                events = [];
                if (hinted || time.GetUtcNow() - lastRefresh >= options.RefreshInterval)
                {
                    events = await RefreshAsync(null, cancellationToken);
                    lastRefresh = time.GetUtcNow();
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

    private async Task<List<SseItem<string>>> RefreshAsync(DateTimeOffset? resumeAfter, CancellationToken cancellationToken)
    {
        storage.ChangeTracker.Clear();
        var live = await RiderLiveReader.ReadAsync(storage, rider, options.SessionGap, time.GetUtcNow().UtcDateTime, null,
            cancellationToken);
        var events = new List<SseItem<string>>();

        var state = JsonSerializer.Serialize(new RiderLiveSessionStateDTO(live?.Session), json);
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
        if (live is null) return events;

        var removedSamples = samples.Keys.Except(live.Samples.Select(s => s.Id)).ToList();
        var removedEntries = entries.Keys.Except(live.Entries.Select(e => e.Id)).ToList();
        if (removedSamples.Count > 0 || removedEntries.Count > 0)
        {
            foreach (var id in removedSamples) samples.Remove(id);
            foreach (var id in removedEntries) entries.Remove(id);
            events.Add(new SseItem<string>(JsonSerializer.Serialize(new RiderLiveRevisedDTO(removedSamples, removedEntries), json),
                RiderLiveEvents.Revised));
        }
        // Changed rows in end-time order, so the last event id a client saw is a safe resume point.
        var changed = new List<(DateTimeOffset TimeEnd, SseItem<string> Item)>();
        foreach (var sample in live.Samples)
        {
            if (samples.TryGetValue(sample.Id, out var sent) && sent == sample) continue;
            samples[sample.Id] = sample;
            changed.Add((sample.TimeEnd, Item(RiderLiveEvents.Sample, sample, sample.TimeEnd)));
        }
        foreach (var entry in live.Entries)
        {
            if (entries.TryGetValue(entry.Id, out var sent) && sent == entry) continue;
            entries[entry.Id] = entry;
            changed.Add((entry.TimeEnd, Item(RiderLiveEvents.Entry, entry, entry.TimeEnd)));
        }
        events.AddRange(changed.OrderBy(c => c.TimeEnd).Select(c => c.Item));
        return events;
    }

    private SseItem<string> Item<T>(string type, T value, DateTimeOffset timeEnd) =>
        new(JsonSerializer.Serialize(value, json), type) { EventId = timeEnd.UtcDateTime.ToString("O") };
}

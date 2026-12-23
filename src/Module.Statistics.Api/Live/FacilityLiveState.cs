using System.Net.ServerSentEvents;
using System.Text.Json;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// What a facility feed last sent: turns each new read into the events that bring a client from the previous state to it.
/// Not thread-safe; the feed holds its lock.
/// </summary>
internal sealed class FacilityLiveState(JsonSerializerOptions json)
{
    private FacilityLiveSnapshotDTO? current;

    /// <summary>The whole state as one event for a client that just connected, or null before the first read.</summary>
    public SseItem<string>? Snapshot() => current is null ? null : Item(FacilityLiveEvents.Snapshot, current);

    public IReadOnlyList<SseItem<string>> Apply(FacilityLiveSnapshotDTO next)
    {
        var previous = current;
        current = next;
        if (previous is null) return [];

        var events = new List<SseItem<string>>();
        var riders = previous.Riders.ToDictionary(r => r.SessionId);
        var present = next.Riders.Select(r => r.SessionId).ToHashSet();
        events.AddRange(previous.Riders.Where(r => !present.Contains(r.SessionId))
            .Select(r => Item(FacilityLiveEvents.Left, new FacilityLiveRiderLeftDTO(r.SessionId))));
        events.AddRange(next.Riders.Where(r => riders.GetValueOrDefault(r.SessionId) != r).Select(r => Item(FacilityLiveEvents.Rider, r)));

        // Rows leave the read when they age out of the window too; only rows still inside it were really removed.
        var since = next.AsOfUtc - next.Window;
        var samples = previous.Samples.ToDictionary(s => s.Id);
        var entries = previous.Entries.ToDictionary(e => e.Id);
        var sampleIds = next.Samples.Select(s => s.Id).ToHashSet();
        var entryIds = next.Entries.Select(e => e.Id).ToHashSet();
        var removedSamples = previous.Samples
            .Where(s => s.TimeEnd >= since && present.Contains(s.SessionId) && !sampleIds.Contains(s.Id)).Select(s => s.Id).ToList();
        var removedEntries = previous.Entries
            .Where(e => e.TimeEnd >= since && present.Contains(e.SessionId) && !entryIds.Contains(e.Id)).Select(e => e.Id).ToList();
        if (removedSamples.Count > 0 || removedEntries.Count > 0)
            events.Add(Item(FacilityLiveEvents.Revised, new FacilityLiveRevisedDTO(removedSamples, removedEntries)));

        events.AddRange(next.Samples.Where(s => samples.GetValueOrDefault(s.Id) != s)
            .Select(s => (s.TimeEnd, Event: Item(FacilityLiveEvents.Sample, s)))
            .Concat(next.Entries.Where(e => entries.GetValueOrDefault(e.Id) != e)
                .Select(e => (e.TimeEnd, Event: Item(FacilityLiveEvents.Entry, e))))
            .OrderBy(row => row.TimeEnd).Select(row => row.Event));
        return events;
    }

    private SseItem<string> Item<T>(string type, T value) => new(JsonSerializer.Serialize(value, json), type);
}

using System.Globalization;
using System.Text.Json;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>What the Live page calls out and lists: every sample (splits, or laps on a one-loop track) or one item.</summary>
public sealed record RiderLiveSource(Guid? StatisticsItemId)
{
    public static readonly RiderLiveSource Samples = new((Guid?)null);
}

/// <summary>One timed row on the Live page: a sample or a result, with its end time and duration.</summary>
public sealed record RiderLiveTime(Guid Id, DateTimeOffset TimeEnd, TimeSpan Duration, double Speed, bool IsValid);

/// <summary>
/// The Live page's state, built from the stream's events (api/rider-sessions-contract.md "Live"). A session event with
/// another id starts over; <see cref="Reset"/> does too, for a reconnect, which sends the whole live session again.
/// </summary>
public sealed class RiderLiveView
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };
    private readonly Dictionary<Guid, RiderLiveSampleDTO> samples = [];
    private readonly Dictionary<Guid, RiderLiveEntryDTO> entries = [];

    public RiderSessionSummaryDTO? Session { get; private set; }

    /// <summary>True once the stream said whether a session is live.</summary>
    public bool Known { get; private set; }

    public void Reset()
    {
        Session = null;
        Known = false;
        samples.Clear();
        entries.Clear();
    }

    /// <summary>Applies one event. Returns the rows it added (not changed ones), oldest first, for callouts.</summary>
    public IReadOnlyList<Guid> Apply(RiderLiveMessage message)
    {
        switch (message.EventType)
        {
            case RiderLiveEvents.Session:
                var state = JsonSerializer.Deserialize<RiderLiveSessionStateDTO>(message.Data, Json);
                if (state?.Session?.Id != Session?.Id)
                {
                    samples.Clear();
                    entries.Clear();
                }
                Session = state?.Session;
                Known = true;
                return [];
            case RiderLiveEvents.Sample:
                var sample = JsonSerializer.Deserialize<RiderLiveSampleDTO>(message.Data, Json)!;
                var newSample = samples.TryAdd(sample.Id, sample);
                if (!newSample) samples[sample.Id] = sample;
                return newSample ? [sample.Id] : [];
            case RiderLiveEvents.Entry:
                var entry = JsonSerializer.Deserialize<RiderLiveEntryDTO>(message.Data, Json)!;
                var newEntry = entries.TryAdd(entry.Id, entry);
                if (!newEntry) entries[entry.Id] = entry;
                return newEntry ? [entry.Id] : [];
            case RiderLiveEvents.Revised:
                var revised = JsonSerializer.Deserialize<RiderLiveRevisedDTO>(message.Data, Json)!;
                foreach (var id in revised.RemovedSampleIds) samples.Remove(id);
                foreach (var id in revised.RemovedEntryIds) entries.Remove(id);
                return [];
            default:
                return [];
        }
    }

    /// <summary>The statistics items with results in the live session, shortest first.</summary>
    public IReadOnlyList<(Guid Id, string Name)> Items => entries.Values
        .GroupBy(e => e.StatisticsItemId)
        .Select(g => (g.Key, g.First().ItemName, g.First().ItemDistanceMetres))
        .OrderBy(i => i.ItemDistanceMetres).ThenBy(i => i.ItemName, StringComparer.Ordinal)
        .Select(i => (i.Key, i.ItemName)).ToList();

    /// <summary>The rows of a source, newest first.</summary>
    public IReadOnlyList<RiderLiveTime> Times(RiderLiveSource source) => (source.StatisticsItemId is { } item
            ? entries.Values.Where(e => e.StatisticsItemId == item).Select(e => new RiderLiveTime(e.Id, e.TimeEnd, e.Duration, e.Speed, e.IsValid))
            : samples.Values.Select(s => new RiderLiveTime(s.Id, s.TimeEnd, s.Duration, s.Speed, true)))
        .OrderByDescending(t => t.TimeEnd).ThenByDescending(t => t.Id).ToList();

    /// <summary>The fastest valid row of a source, or null.</summary>
    public RiderLiveTime? Best(RiderLiveSource source) =>
        Times(source).Where(t => t.IsValid).OrderBy(t => t.Duration).ThenBy(t => t.TimeEnd).FirstOrDefault();

    /// <summary>The latest passing seen: the newest sample's end, or the session's end.</summary>
    public DateTimeOffset? LastPassing => samples.Count > 0 ? samples.Values.Max(s => s.TimeEnd) : Session?.TimeEnd;

    /// <summary>The row of a source with this id, when it belongs to the source.</summary>
    public RiderLiveTime? Find(RiderLiveSource source, Guid id) => Times(source).FirstOrDefault(t => t.Id == id);
}

/// <summary>How a time is spoken on the Live page.</summary>
public enum RiderLiveCalloutFormat
{
    /// <summary>The seconds' last digit and the tenths, as pacing is called on the track: 22.2 s is "two two".</summary>
    Short,
    /// <summary>The whole time in seconds and tenths: 22.2 s is "22.2" (minutes too above a minute).</summary>
    Full
}

public static class RiderLiveCallout
{
    /// <summary>
    /// The words to speak for <paramref name="duration"/>, rounded to tenths. Short: "2 2" for 22.2 s (the speech engine
    /// reads the digits in the page's language). Full: "22.2", or "1 05.3" above a minute, with the culture's decimal sign.
    /// </summary>
    public static string Text(TimeSpan duration, RiderLiveCalloutFormat format, CultureInfo culture)
    {
        var tenths = (long)Math.Round(duration.TotalSeconds * 10, MidpointRounding.AwayFromZero);
        var seconds = tenths / 10;
        var tenth = tenths % 10;
        if (format == RiderLiveCalloutFormat.Short)
            return $"{seconds % 10} {tenth}";
        var separator = culture.NumberFormat.NumberDecimalSeparator;
        return seconds >= 60
            ? $"{seconds / 60} {seconds % 60:00}{separator}{tenth}"
            : $"{seconds}{separator}{tenth}";
    }
}

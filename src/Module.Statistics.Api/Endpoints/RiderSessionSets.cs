using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A session's sets, flying efforts and speed line from all its samples (docs/rider-sessions-plan.md, phase 5), so the
/// session page loads the samples of one set only when it is opened. A break is leaving the track: no passing for
/// <see cref="SessionBuilder.MovingPause"/> or more, which shows as a sample that long or a gap between samples.
/// </summary>
internal static class RiderSessionSets
{
    /// <summary>The most samples read for one session (a whole day on the track is a few thousand).</summary>
    internal const int MaxSamples = 50_000;
    /// <summary>The most speed points over all sets; longer sessions average consecutive samples.</summary>
    internal const int MaxSpeedPoints = 600;
    internal static readonly IReadOnlyList<double> FlyingDistances = [500, 1000];

    internal readonly record struct SampleRow(DateTime TimeStart, DateTime TimeEnd, TimeSpan Duration, double Distance, double Speed);

    internal readonly record struct EntryRow(DateTime TimeStart, DateTime TimeEnd, bool IsValid);

    internal static RiderSessionSetsDTO Build(IReadOnlyList<SampleRow> samples, IReadOnlyList<EntryRow> entries, bool truncated)
    {
        var sorted = samples.OrderBy(s => s.TimeStart).ThenBy(s => s.TimeEnd).ToArray();
        var invalid = InvalidSamples(sorted, entries);
        var sets = Split(sorted);
        var moving = sets.Sum(set => set.Samples.Count(i => Moving(sorted[i]) && !invalid[i]));
        var dtos = sets.Select((set, index) =>
        {
            var shown = set.Samples.Where(i => Moving(sorted[i]) && !invalid[i]).Select(i => sorted[i]).ToList();
            var budget = moving <= MaxSpeedPoints ? shown.Count : Math.Max(1, (int)((long)shown.Count * MaxSpeedPoints / moving));
            var top = set.Samples.Where(i => !invalid[i] && double.IsFinite(sorted[i].Speed)).Select(i => sorted[i].Speed).DefaultIfEmpty(double.NaN).Max();
            return new RiderSessionSetDTO(index + 1, Utc(sorted[set.Samples[0]].TimeStart), Utc(sorted[set.Samples[^1]].TimeEnd),
                set.Samples.Sum(i => sorted[i].Distance), double.IsNaN(top) ? null : top, set.BreakBefore, set.Samples.Count,
                Speed(shown, budget));
        }).ToList();
        var flying = FlyingDistances.Select(metres => FastestFlying(sorted, metres, invalid)).OfType<RiderFlyingEffortDTO>().ToList();
        return new RiderSessionSetsDTO(dtos, flying, truncated);
    }

    private static bool Moving(SampleRow sample) =>
        sample.Duration > TimeSpan.Zero && sample.Duration < SessionBuilder.MovingPause && double.IsFinite(sample.Speed);

    private sealed record SetRange(List<int> Samples, TimeSpan? BreakBefore);

    /// <summary>Sets in time order as indexes into <paramref name="sorted"/>; pause samples belong to no set.</summary>
    private static List<SetRange> Split(SampleRow[] sorted)
    {
        var sets = new List<SetRange>();
        var current = new List<int>();
        TimeSpan? breakBefore = null;
        DateTime? previousEnd = null;

        void Close()
        {
            if (current.Count == 0) return;
            sets.Add(new SetRange([.. current], breakBefore));
            current.Clear();
        }

        for (var i = 0; i < sorted.Length; i++)
        {
            var sample = sorted[i];
            var gap = previousEnd is { } end && sample.TimeStart > end ? sample.TimeStart - end : TimeSpan.Zero;
            previousEnd = sample.TimeEnd;
            if (sample.Duration >= SessionBuilder.MovingPause)
            {
                Close();
                breakBefore = gap + sample.Duration;
                continue;
            }
            if (gap >= SessionBuilder.MovingPause)
            {
                Close();
                breakBefore = gap;
            }
            else if (gap > TimeSpan.Zero && current.Count == 0 && breakBefore is { } pause)
            {
                breakBefore = pause + gap;
            }
            current.Add(i);
        }
        Close();
        return sets;
    }

    /// <summary>
    /// The speed line: one point per sample at its end, or, over <paramref name="budget"/>, the average speed (distance over
    /// time) of runs of consecutive samples at the run's end.
    /// </summary>
    private static List<RiderSessionSpeedPointDTO> Speed(List<SampleRow> samples, int budget)
    {
        if (samples.Count <= budget)
            return samples.Select(s => new RiderSessionSpeedPointDTO(Utc(s.TimeEnd), s.Speed)).ToList();
        var points = new List<RiderSessionSpeedPointDTO>(budget);
        for (var bucket = 0; bucket < budget; bucket++)
        {
            var from = (int)((long)bucket * samples.Count / budget);
            var to = (int)((long)(bucket + 1) * samples.Count / budget);
            if (to <= from) continue;
            double distance = 0, seconds = 0;
            for (var i = from; i < to; i++)
            {
                distance += samples[i].Distance;
                seconds += samples[i].Duration.TotalSeconds;
            }
            if (seconds > 0) points.Add(new RiderSessionSpeedPointDTO(Utc(samples[to - 1].TimeEnd), distance / seconds));
        }
        return points;
    }

    /// <summary>
    /// Samples of an invalid effort: the shortest results wholly covering the sample are all invalid. The shortest result
    /// judges the sample, so a too-fast lap from a double read is left out even inside a valid longer result, while valid
    /// laps inside an invalid longer result stay. Samples no result covers stay.
    /// </summary>
    internal static bool[] InvalidSamples(SampleRow[] sorted, IEnumerable<EntryRow> entries)
    {
        var starts = sorted.Select(s => s.TimeStart).ToArray();
        var finest = new (TimeSpan Duration, bool Valid)?[sorted.Length];
        foreach (var entry in entries)
        {
            var duration = entry.TimeEnd - entry.TimeStart;
            if (duration <= TimeSpan.Zero) continue;
            var index = Array.BinarySearch(starts, entry.TimeStart);
            if (index < 0) index = ~index;
            else while (index > 0 && starts[index - 1] == entry.TimeStart) index--;
            for (; index < sorted.Length && starts[index] < entry.TimeEnd; index++)
            {
                if (sorted[index].TimeEnd > entry.TimeEnd) continue;
                finest[index] = finest[index] is not { } current || duration < current.Duration
                    ? (duration, entry.IsValid)
                    : duration == current.Duration ? (duration, current.Valid || entry.IsValid) : current;
            }
        }
        return finest.Select(f => f is { Valid: false }).ToArray();
    }

    /// <summary>
    /// The fastest run of consecutive moving samples covering at least <paramref name="metres"/>, without crossing a pause.
    /// The time is the run's average speed over exactly the target distance, so it is an estimate between timing points.
    /// A sample of an invalid effort (<paramref name="invalid"/>, by index) breaks the run like a pause, so a double read
    /// never makes a flying effort.
    /// </summary>
    internal static RiderFlyingEffortDTO? FastestFlying(SampleRow[] sorted, double metres, bool[]? invalid = null)
    {
        if (metres <= 0) return null;
        RiderFlyingEffortDTO? best = null;
        var window = new Queue<SampleRow>();
        double distance = 0, seconds = 0;
        DateTime? previousEnd = null;
        for (var i = 0; i < sorted.Length; i++)
        {
            var sample = sorted[i];
            var moving = invalid?[i] != true && sample.Duration > TimeSpan.Zero && sample.Duration < SessionBuilder.MovingPause
                && sample.Distance > 0 && double.IsFinite(sample.Distance);
            if (!moving || (previousEnd is { } end && sample.TimeStart != end))
            {
                window.Clear();
                distance = seconds = 0;
            }
            previousEnd = sample.TimeEnd;
            if (!moving) continue;
            window.Enqueue(sample);
            distance += sample.Distance;
            seconds += sample.Duration.TotalSeconds;
            while (window.Count > 1 && distance - window.Peek().Distance >= metres)
            {
                var first = window.Dequeue();
                distance -= first.Distance;
                seconds -= first.Duration.TotalSeconds;
            }
            if (distance < metres) continue;
            var speed = distance / seconds;
            if (best is null || speed > best.SpeedMetresPerSecond)
                best = new RiderFlyingEffortDTO(metres, TimeSpan.FromSeconds(metres / speed), speed);
        }
        return best;
    }

    private static DateTimeOffset Utc(DateTime value) => RiderSessionEndpoints.Utc(value);
}

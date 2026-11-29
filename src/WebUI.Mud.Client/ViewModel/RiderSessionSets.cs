using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>One stretch of riding between track exits inside a session. Speeds are metres per second.</summary>
public sealed record RiderSessionSet(
    int Number,
    DateTimeOffset Start,
    DateTimeOffset End,
    double DistanceMetres,
    double MaxSpeed,
    TimeSpan? BreakBefore,
    IReadOnlyList<RiderSessionSampleDTO> Samples)
{
    public TimeSpan Duration => End - Start;
    public double? AverageSpeed => Duration > TimeSpan.Zero ? DistanceMetres / Duration.TotalSeconds : null;

    /// <summary>Whether the result was ridden wholly inside this set.</summary>
    public bool Contains(RiderSessionEntryDTO entry) => entry.TimeStart >= Start && entry.TimeEnd <= End;
}

/// <summary>
/// Splits a session into sets (docs/rider-sessions-plan.md, phase 5). A break is leaving the track: no passing for
/// 2 minutes or more, which shows as a sample of that length or a gap between samples. Sets never cross sessions.
/// </summary>
public static class RiderSessionSets
{
    public static IReadOnlyList<RiderSessionSet> Split(IEnumerable<RiderSessionSampleDTO> samples)
    {
        var sets = new List<RiderSessionSet>();
        var current = new List<RiderSessionSampleDTO>();
        TimeSpan? breakBefore = null;
        DateTimeOffset? previousEnd = null;

        void Close()
        {
            if (current.Count == 0) return;
            sets.Add(new RiderSessionSet(sets.Count + 1, current[0].TimeStart, current[^1].TimeEnd,
                current.Sum(s => s.DistanceMetres), current.Max(s => s.Speed), breakBefore, current.ToList()));
            current.Clear();
        }

        foreach (var sample in samples.OrderBy(s => s.TimeStart).ThenBy(s => s.TimeEnd))
        {
            var gap = previousEnd is { } end && sample.TimeStart > end ? sample.TimeStart - end : TimeSpan.Zero;
            previousEnd = sample.TimeEnd;
            if (sample.Duration >= RiderSessionChartView.MovingPause)
            {
                Close();
                breakBefore = gap + sample.Duration;
                continue;
            }
            if (gap >= RiderSessionChartView.MovingPause)
            {
                Close();
                breakBefore = gap;
            }
            else if (gap > TimeSpan.Zero && current.Count == 0 && breakBefore is { } pause)
            {
                breakBefore = pause + gap;
            }
            current.Add(sample);
        }
        Close();
        return sets;
    }

    /// <summary>The best valid result per item ridden wholly inside the set, in <paramref name="itemOrder"/>.</summary>
    public static IReadOnlyList<RiderSessionEntryDTO> Bests(RiderSessionSet set, IEnumerable<RiderSessionEntryDTO> entries,
        IReadOnlyList<Guid> itemOrder) =>
        entries.Where(e => e.IsValid && itemOrder.Contains(e.StatisticsItemId) && set.Contains(e))
            .GroupBy(e => e.StatisticsItemId)
            .Select(g => g.OrderBy(e => e.Duration).ThenBy(e => e.TimeEnd).ThenBy(e => e.Id).First())
            .OrderBy(e => itemOrder.ToList().IndexOf(e.StatisticsItemId))
            .ToList();
}

using MudBlazor;
using MudBlazor.Charts;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>The spread of a rider's valid attempts at one item in a session.</summary>
public sealed record RiderItemConsistency(int Count, TimeSpan Median, double StandardDeviationSeconds);

/// <summary>The fastest stretch of at least a given distance in a session.</summary>
public sealed record RiderFlyingEffort(double TargetMetres, TimeSpan Time, double SpeedMetresPerSecond);

/// <summary>Values derived on the page from a session's entries and samples (docs/rider-sessions-plan.md, phase 4).</summary>
public static class RiderSessionExtras
{
    public static readonly IReadOnlyList<double> FlyingDistances = [500, 1000];

    /// <summary>Median and sample standard deviation of the valid attempts at the item; null below two attempts.</summary>
    public static RiderItemConsistency? Consistency(IEnumerable<RiderSessionEntryDTO> entries, Guid statisticsItemId)
    {
        var seconds = entries.Where(e => e.StatisticsItemId == statisticsItemId && e.IsValid && e.Duration > TimeSpan.Zero)
            .Select(e => e.Duration.TotalSeconds).Order().ToList();
        if (seconds.Count < 2) return null;
        var middle = seconds.Count / 2;
        var median = seconds.Count % 2 == 1 ? seconds[middle] : (seconds[middle - 1] + seconds[middle]) / 2;
        var mean = seconds.Average();
        var deviation = Math.Sqrt(seconds.Sum(s => (s - mean) * (s - mean)) / (seconds.Count - 1));
        return new RiderItemConsistency(seconds.Count, TimeSpan.FromSeconds(median), deviation);
    }

    /// <summary>
    /// The fastest run of consecutive moving samples covering at least <paramref name="metres"/>, without crossing a
    /// pause (a sample of 2 minutes or more). The time is the run's average speed over exactly the target distance,
    /// so it is an estimate between timing points; null when no run is long enough.
    /// </summary>
    public static RiderFlyingEffort? FastestFlying(IEnumerable<RiderSessionSampleDTO> samples, double metres)
    {
        if (metres <= 0) return null;
        RiderFlyingEffort? best = null;
        var window = new Queue<RiderSessionSampleDTO>();
        double distance = 0, seconds = 0;
        DateTimeOffset? previousEnd = null;
        foreach (var sample in samples.OrderBy(s => s.TimeStart))
        {
            var moving = sample.Duration > TimeSpan.Zero && sample.Duration < RiderSessionChartView.MovingPause
                && sample.DistanceMetres > 0 && double.IsFinite(sample.DistanceMetres);
            if (!moving || (previousEnd is { } end && sample.TimeStart != end))
            {
                window.Clear();
                distance = seconds = 0;
            }
            previousEnd = sample.TimeEnd;
            if (!moving) continue;
            window.Enqueue(sample);
            distance += sample.DistanceMetres;
            seconds += sample.Duration.TotalSeconds;
            while (window.Count > 1 && distance - window.Peek().DistanceMetres >= metres)
            {
                var first = window.Dequeue();
                distance -= first.DistanceMetres;
                seconds -= first.Duration.TotalSeconds;
            }
            if (distance < metres) continue;
            var speed = distance / seconds;
            if (best is null || speed > best.SpeedMetresPerSecond)
                best = new RiderFlyingEffort(metres, TimeSpan.FromSeconds(metres / speed), speed);
        }
        return best;
    }

    /// <summary>Seconds faster (negative) or slower (positive) than the best in the previous session with the item.</summary>
    public static double? GapToPreviousSeconds(RiderSessionItemBestDTO best) =>
        best is { BestDuration: { } now, PreviousBestDuration: { } before } ? (now - before).TotalSeconds : null;

    /// <summary>The trend chart: best seconds per session at the session's local start time.</summary>
    public static ChartSeries<double> Trend(RiderItemTrendDTO trend, EffectiveDisplaySettings display, string name) => new()
    {
        Name = name,
        Data = trend.Sessions.OrderBy(p => p.TimeStart)
            .Select(p => new TimeValue<double>(display.Local(p.TimeStart).DateTime, p.BestDuration.TotalSeconds)).ToList()
    };

    /// <summary>Date labels spread over the trend's range, at least a day apart.</summary>
    public static TimeSeriesChartOptions TrendOptions(RiderItemTrendDTO trend) => TimeOptions(trend.Sessions.Select(p => p.TimeStart).ToList());

    /// <summary>Date labels for the drop-off trend, spread like <see cref="TrendOptions(RiderItemTrendDTO)"/>.</summary>
    public static TimeSeriesChartOptions TrendOptions(RiderDropOffTrendDTO trend) => TimeOptions(trend.Sessions.Select(p => p.TimeStart).ToList());

    /// <summary>
    /// The drop-off trend in percent (docs/sprint-breakdown-plan.md): the median of each session's efforts and the drop-off of
    /// its fastest effort; sessions without a value are left out of that line.
    /// </summary>
    public static List<ChartSeries<double>> DropOff(RiderDropOffTrendDTO trend, EffectiveDisplaySettings display, string median, string fastest)
    {
        ChartSeries<double> Line(string name, Func<RiderSessionDropOffPointDTO, double?> value) => new()
        {
            Name = name,
            Data = trend.Sessions.OrderBy(p => p.TimeStart).Where(p => value(p) is not null)
                .Select(p => new TimeValue<double>(display.Local(p.TimeStart).DateTime, Math.Round(value(p)!.Value * 100, 1))).ToList()
        };
        return [Line(median, p => p.MedianDropOff), Line(fastest, p => p.FastestDropOff)];
    }

    /// <summary>True when at least one session has a drop-off, so the drop-off trend is worth showing.</summary>
    public static bool HasDropOff(RiderDropOffTrendDTO? trend) =>
        trend is not null && trend.Sessions.Any(p => p.MedianDropOff is not null || p.FastestDropOff is not null);

    private static TimeSeriesChartOptions TimeOptions(IReadOnlyList<DateTimeOffset> times)
    {
        var range = times.Count < 2 ? TimeSpan.Zero : times.Max() - times.Min();
        return new TimeSeriesChartOptions
        {
            ShowDataMarkers = true,
            TimeLabelSpacing = TimeSpan.FromDays(Math.Max(1, Math.Ceiling(range.TotalDays / 6))),
            TimeLabelFormat = "d",
            TooltipTimeLabelFormat = "g"
        };
    }

    /// <summary>Items to offer for the trend: the rider's saved choice first, then the others in the order first seen.</summary>
    public static IReadOnlyList<RiderSessionItemDTO> TrendItems(IEnumerable<RiderSessionSummaryDTO> sessions, IReadOnlyList<Guid> saved)
    {
        var seen = sessions.SelectMany(s => s.Items).DistinctBy(i => i.StatisticsItemId).ToList();
        // Saved items first, then the rest; each group in the standard item order (lap first, then by distance).
        return StatisticsItemOrder.Sort(seen, i => i.Name, isLap: i => i.IsLap).OrderBy(i => saved.Contains(i.StatisticsItemId) ? 0 : 1).ToList();
    }
}

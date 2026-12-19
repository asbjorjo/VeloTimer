using MudBlazor;
using MudBlazor.Charts;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>Chart series for a rider session; x is the rider's local time, y is in the rider's display units.</summary>
public static class RiderSessionChartView
{
    /// <summary>Samples this long or longer are pauses, matching the moving time rule in the recompute.</summary>
    public static readonly TimeSpan MovingPause = TimeSpan.FromMinutes(2);

    /// <summary>Speed at the end of each moving sample. Pauses are left out so stops do not draw as slow riding, and so are
    /// the <paramref name="invalid"/> samples (see <see cref="InvalidSamples"/>).</summary>
    public static ChartSeries<double> Speed(IEnumerable<RiderSessionSampleDTO> samples, EffectiveDisplaySettings display, string name,
        IReadOnlySet<RiderSessionSampleDTO>? invalid = null) => new()
    {
        Name = name,
        Data = samples
            .Where(s => s.Duration > TimeSpan.Zero && s.Duration < MovingPause && double.IsFinite(s.Speed))
            .Where(s => invalid is null || !invalid.Contains(s))
            .OrderBy(s => s.TimeEnd)
            .Select(s => new TimeValue<double>(display.Local(s.TimeEnd).DateTime, display.SpeedFromKilometresPerHour(s.Speed * 3.6)))
            .ToList()
    };

    /// <summary>Most sets that get a series and colour of their own; beyond this the speed chart uses one series.</summary>
    public const int MaxSetSeries = 10;

    /// <summary>Speed as one series per set, so the line breaks at every track exit; one series for one set or very many.</summary>
    public static List<ChartSeries<double>> SpeedBySet(IReadOnlyList<RiderSessionSetDTO> sets, EffectiveDisplaySettings display,
        string name, Func<int, string> setName) =>
        sets.Count is > 1 and <= MaxSetSeries
            ? sets.Select(set => Speed(set.Speed, display, setName(set.Number))).ToList()
            : [Speed(sets.SelectMany(set => set.Speed), display, name)];

    /// <summary>A set's speed line from Statistics, which already leaves out pauses and invalid efforts.</summary>
    public static ChartSeries<double> Speed(IEnumerable<RiderSessionSpeedPointDTO> points, EffectiveDisplaySettings display, string name) => new()
    {
        Name = name,
        Data = points.Where(p => double.IsFinite(p.Speed)).OrderBy(p => p.Time)
            .Select(p => new TimeValue<double>(display.Local(p.Time).DateTime, display.SpeedFromKilometresPerHour(p.Speed * 3.6)))
            .ToList()
    };

    /// <summary>
    /// Samples that belong to an invalid effort: the shortest results ridden over the sample (those wholly covering it) are
    /// all invalid. The shortest result judges the sample, so a too-fast lap from a double read is left out even inside a
    /// valid longer result, while valid laps inside an invalid longer result stay. Samples no result covers stay.
    /// </summary>
    public static IReadOnlySet<RiderSessionSampleDTO> InvalidSamples(IEnumerable<RiderSessionSampleDTO> samples,
        IEnumerable<RiderSessionEntryDTO> entries)
    {
        var sorted = samples.OrderBy(s => s.TimeStart).ThenBy(s => s.TimeEnd).ToArray();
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
        var invalid = new HashSet<RiderSessionSampleDTO>();
        for (var i = 0; i < sorted.Length; i++)
            if (finest[i] is { Valid: false }) invalid.Add(sorted[i]);
        return invalid;
    }

    /// <summary>Seconds of each valid attempt at the item, at the attempt's end. Invalid attempts are left out.</summary>
    public static ChartSeries<double> ItemTimes(IEnumerable<RiderSessionEntryDTO> entries, Guid statisticsItemId,
        EffectiveDisplaySettings display, string name) => new()
    {
        Name = name,
        Data = entries
            .Where(e => e.StatisticsItemId == statisticsItemId && e.IsValid && e.Duration > TimeSpan.Zero)
            .OrderBy(e => e.TimeEnd)
            .Select(e => new TimeValue<double>(display.Local(e.TimeEnd).DateTime, e.Duration.TotalSeconds))
            .ToList()
    };

    /// <summary>About six time-of-day labels over the session, on whole minutes; markers only for short series.</summary>
    /// <remarks>
    /// With <paramref name="culture"/> (the display date/time culture) the labels use its patterns, so the
    /// chosen 12/24-hour clock applies; without it they use the standard "t"/"T" formats.
    /// </remarks>
    public static TimeSeriesChartOptions Options(TimeSpan sessionLength, bool markers, System.Globalization.CultureInfo? culture = null)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(sessionLength.TotalMinutes / 6));
        return new TimeSeriesChartOptions
        {
            ShowDataMarkers = markers,
            TimeLabelSpacing = TimeSpan.FromMinutes(minutes),
            TimeLabelFormat = culture?.DateTimeFormat.ShortTimePattern ?? "t",
            TooltipTimeLabelFormat = culture?.DateTimeFormat.LongTimePattern ?? "T"
        };
    }
}

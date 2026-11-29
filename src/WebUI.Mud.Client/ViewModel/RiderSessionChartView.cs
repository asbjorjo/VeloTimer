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

    /// <summary>Speed at the end of each moving sample. Pauses are left out so stops do not draw as slow riding.</summary>
    public static ChartSeries<double> Speed(IEnumerable<RiderSessionSampleDTO> samples, EffectiveDisplaySettings display, string name) => new()
    {
        Name = name,
        Data = samples
            .Where(s => s.Duration > TimeSpan.Zero && s.Duration < MovingPause && double.IsFinite(s.Speed))
            .OrderBy(s => s.TimeEnd)
            .Select(s => new TimeValue<double>(display.Local(s.TimeEnd).DateTime, display.SpeedFromKilometresPerHour(s.Speed * 3.6)))
            .ToList()
    };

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
    public static TimeSeriesChartOptions Options(TimeSpan sessionLength, bool markers)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(sessionLength.TotalMinutes / 6));
        return new TimeSeriesChartOptions
        {
            ShowDataMarkers = markers,
            TimeLabelSpacing = TimeSpan.FromMinutes(minutes),
            TimeLabelFormat = "t",
            TooltipTimeLabelFormat = "T"
        };
    }
}

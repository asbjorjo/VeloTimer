using MudBlazor;
using MudBlazor.Charts;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>The status chip shown for a loop on the loop health overview.</summary>
public enum LoopHealthState
{
    Ok,
    NoStatus,
    Stale,
    NoTimeSync,
    WeakReads
}

/// <summary>
/// Presentation rules for loop health, matching docs/timing-loop-health-runbook.md. "Weak reads" uses the decoder's own
/// low flags; Timing applies no thresholds to numeric strength or hits.
/// </summary>
public static class LoopHealthView
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);
    public const int WeakReadsMinimumPassings = 20;
    public const double WeakReadsRatio = 0.2;
    public const double ZeroCelsiusInKelvin = 273.15;

    public static LoopHealthState State(LoopHealthCurrent loop, DateTimeOffset now)
    {
        if (loop.LastStatusAt is not { } last) return LoopHealthState.NoStatus;
        if (now - last > StaleAfter) return LoopHealthState.Stale;
        if (loop.TimeSynchronised == false) return LoopHealthState.NoTimeSync;
        if (loop.Passings >= WeakReadsMinimumPassings && WeakRatio(loop) > WeakReadsRatio) return LoopHealthState.WeakReads;
        return LoopHealthState.Ok;
    }

    public static Color StateColor(LoopHealthState state) => state switch
    {
        LoopHealthState.Ok => Color.Success,
        LoopHealthState.NoStatus => Color.Default,
        LoopHealthState.Stale => Color.Warning,
        _ => Color.Error
    };

    /// <summary>Share of passings flagged low strength or low hits (the larger of the two).</summary>
    public static double WeakRatio(LoopHealthCurrent loop) =>
        loop.Passings == 0 ? 0 : (double)Math.Max(loop.LowStrengthPassings, loop.LowHitsPassings) / loop.Passings;

    public static double? Ratio(int count, int total) => total == 0 ? null : (double)count / total;

    public static double Celsius(double kelvin) => kelvin - ZeroCelsiusInKelvin;

    /// <summary>
    /// Time series options with about six axis labels: times of day up to a day, dates beyond. Formats follow the current
    /// culture, or the patterns of <paramref name="culture"/> (the display date/time culture, which carries the
    /// chosen 12/24-hour clock) when given; tooltips show date and time.
    /// </summary>
    public static TimeSeriesChartOptions ChartOptions(TimeSpan range, TimeSpan bucket, System.Globalization.CultureInfo? culture = null)
    {
        var spacing = TimeSpan.FromTicks(Math.Max(bucket.Ticks, (long)Math.Ceiling(range.Ticks / 6.0 / bucket.Ticks) * bucket.Ticks));
        return new TimeSeriesChartOptions
        {
            ShowDataMarkers = false,
            ChartPalette = VeloTime.WebUI.Mud.Client.Components.Ui.ChartColors.Palette,
            TimeLabelSpacing = spacing,
            TimeLabelFormat = range <= TimeSpan.FromDays(1)
                ? culture?.DateTimeFormat.ShortTimePattern ?? "t"
                : culture?.DateTimeFormat.ShortDatePattern ?? "d",
            TooltipTimeLabelFormat = culture is null ? "g" : $"{culture.DateTimeFormat.ShortDatePattern} {culture.DateTimeFormat.ShortTimePattern}"
        };
    }

    /// <summary>SVG polyline points for a sparkline of <paramref name="values"/> in a box of the given size; gaps are skipped.</summary>
    public static string SparklinePoints(IReadOnlyList<double?> values, double width, double height) =>
        VeloTime.WebUI.Mud.Client.Components.Ui.ChartColors.SparklinePoints(values, width, height);

    /// <summary>Range presets on the installation page; each ends now and refreshes automatically.</summary>
    public static IReadOnlyList<(string Key, TimeSpan Length)> Presets { get; } =
    [
        ("1h", TimeSpan.FromHours(1)), ("6h", TimeSpan.FromHours(6)), ("24h", TimeSpan.FromHours(24)),
        ("7d", TimeSpan.FromDays(7)), ("30d", TimeSpan.FromDays(30))
    ];

    /// <summary>Builds one chart series per loop from the values <paramref name="select"/> returns; buckets without a value are left out.</summary>
    public static List<ChartSeries<double>> PerLoop(LoopHealthSeries series, Func<LoopHealthBucket, double?> select,
        Func<DateTimeOffset, DateTime> local, string? suffix = null) =>
        series.Loops
            .Select(loop => new ChartSeries<double>
            {
                Name = suffix is null ? Name(loop) : $"{Name(loop)} {suffix}",
                Data = loop.Buckets.Where(b => select(b).HasValue).Select(b => new TimeValue<double>(local(b.Start), select(b)!.Value)).ToList()
            })
            .Where(s => s.Data.Count > 0)
            .ToList();

    /// <summary>One series summing <paramref name="select"/> over the selected loops per bucket.</summary>
    public static ChartSeries<double> Total(LoopHealthSeries series, string name, Func<LoopHealthBucket, double> select,
        Func<DateTimeOffset, DateTime> local) => new()
        {
            Name = name,
            Data = series.Loops.SelectMany(l => l.Buckets).GroupBy(b => b.Start).OrderBy(g => g.Key)
                .Select(g => new TimeValue<double>(local(g.Key), g.Sum(select))).ToList()
        };

    public static bool Any(LoopHealthSeries series, Func<LoopHealthBucket, bool> predicate) =>
        series.Loops.Any(l => l.Buckets.Any(predicate));

    public static string Name(LoopHealthLoopSeries loop) => string.IsNullOrWhiteSpace(loop.Description) ? loop.LoopId : loop.Description;

    public static string Name(LoopHealthCurrent loop) => string.IsNullOrWhiteSpace(loop.Description) ? loop.LoopId : loop.Description;
}

using System.Globalization;
using MudBlazor;
using MudBlazor.Charts;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>
/// Chart series and figures for a session's device data (api/device-recording-contract.md): x is the rider's local time,
/// speed is in the rider's speed unit, heart rate in beats per minute, power in watts and cadence in revolutions per minute.
/// </summary>
public static class DeviceDataChartView
{
    /// <summary>Most points drawn per chart; longer sessions are averaged over consecutive samples.</summary>
    public const int MaxPoints = 900;

    /// <summary>Whether any sample carries the pinned device speed (some recording's speed was accepted).</summary>
    public static bool HasDeviceSpeed(IEnumerable<DeviceSampleDTO> samples) => samples.Any(s => s.Speed is { } speed && double.IsFinite(speed));

    /// <summary>The pinned device speed as one series per set (so the line breaks at track exits), like the session's own
    /// speed chart; one series for one set, no sets or very many.</summary>
    public static List<ChartSeries<double>> Speed(IReadOnlyList<DeviceSampleDTO> samples, IReadOnlyList<DeviceSetDTO> sets,
        EffectiveDisplaySettings display, string name, Func<int, string> setName)
    {
        var withSpeed = samples.Where(s => s.Speed is { } speed && double.IsFinite(speed)).OrderBy(s => s.Time).ToList();
        if (sets.Count is > 1 and <= RiderSessionChartView.MaxSetSeries)
        {
            var stride = Stride(withSpeed.Count);
            return sets.Select((set, index) => Series(setName(index + 1),
                withSpeed.Where(s => s.Time >= set.Start && s.Time <= set.End).ToList(),
                s => display.SpeedFromKilometresPerHour(s.Speed!.Value * 3.6), display, stride)).ToList();
        }
        return [Series(name, withSpeed, s => display.SpeedFromKilometresPerHour(s.Speed!.Value * 3.6), display, Stride(withSpeed.Count))];
    }

    public static ChartSeries<double> HeartRate(IReadOnlyList<DeviceSampleDTO> samples, EffectiveDisplaySettings display, string name) =>
        Metric(samples, s => s.HeartRate, display, name);

    public static ChartSeries<double> Power(IReadOnlyList<DeviceSampleDTO> samples, EffectiveDisplaySettings display, string name) =>
        Metric(samples, s => s.Power, display, name);

    public static ChartSeries<double> Cadence(IReadOnlyList<DeviceSampleDTO> samples, EffectiveDisplaySettings display, string name) =>
        Metric(samples, s => s.Cadence, display, name);

    /// <summary>A whole-session series of one device value, averaged over consecutive samples when there are many.</summary>
    public static ChartSeries<double> Metric(IReadOnlyList<DeviceSampleDTO> samples, Func<DeviceSampleDTO, int?> value,
        EffectiveDisplaySettings display, string name)
    {
        var present = samples.Where(s => value(s).HasValue).OrderBy(s => s.Time).ToList();
        return Series(name, present, s => value(s)!.Value, display, Stride(present.Count));
    }

    /// <summary>"+1.3 %" for 0.013: how much further than the measuring line a set was ridden, signed, one decimal.</summary>
    public static string ExtraDistance(double ratio, CultureInfo culture) =>
        Conditions.ConditionsFormat.Signed(Math.Round(ratio * 100, 1), culture) + " %";

    /// <summary>The distance over the measuring line of the device set that starts with <paramref name="set"/>, or null.</summary>
    public static double? ExtraDistanceFor(RiderSessionSetDTO set, IReadOnlyList<DeviceSetDTO> deviceSets) =>
        deviceSets.FirstOrDefault(d => d.Start == set.Start)?.ExtraDistanceRatio
        ?? deviceSets.FirstOrDefault(d => d.Start < set.End && d.End > set.Start)?.ExtraDistanceRatio;

    /// <summary>The gear ridden from <paramref name="start"/> to <paramref name="end"/> (a set or a result in one): its
    /// device set's metres per crank revolution, or null.</summary>
    public static double? DevelopmentFor(DateTimeOffset start, DateTimeOffset end, IReadOnlyList<DeviceSetDTO> deviceSets) =>
        deviceSets.FirstOrDefault(d => d.Start < end && d.End > start)?.DevelopmentMetres;

    /// <summary>Samples averaged per chart point, so a chart draws at most <see cref="MaxPoints"/> points.</summary>
    public static int Stride(int count) => Math.Max(1, (int)Math.Ceiling(count / (double)MaxPoints));

    private static ChartSeries<double> Series(string name, IReadOnlyList<DeviceSampleDTO> samples, Func<DeviceSampleDTO, double> value,
        EffectiveDisplaySettings display, int stride)
    {
        var data = new List<TimeValue<double>>(samples.Count / stride + 1);
        for (var start = 0; start < samples.Count; start += stride)
        {
            var end = Math.Min(samples.Count, start + stride);
            var sum = 0.0;
            for (var i = start; i < end; i++) sum += value(samples[i]);
            // The middle sample's time stands for the group.
            data.Add(new TimeValue<double>(display.Local(samples[(start + end - 1) / 2].Time).DateTime, sum / (end - start)));
        }
        return new ChartSeries<double> { Name = name, Data = data };
    }
}

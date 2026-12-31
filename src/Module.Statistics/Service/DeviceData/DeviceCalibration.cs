using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Service.DeviceData;

/// <summary>One sample of a riding session: two consecutive passings and the track distance between them (metres).</summary>
public readonly record struct TimingInterval(DateTime TimeStart, DateTime TimeEnd, double DistanceMetres);

/// <summary>One recorded second of a device, on the device's clock. Quantities in SI units, temperature in kelvin.</summary>
public readonly record struct DeviceRecord(DateTime Time, double? DistanceMetres, double? Speed, int? HeartRate, int? Power, int? Cadence,
    double? Temperature = null);

/// <summary>A device record on the session's timeline: distance and speed pinned to the passings (null in pauses or
/// without accepted speed), heart rate, power, cadence and temperature from the device.</summary>
public readonly record struct PinnedSample(DateTime Time, double? DistanceMetres, double? Speed, int? HeartRate, int? Power, int? Cadence,
    double? Temperature = null);

/// <summary>A set of the session (riding between track exits), as the session's <c>/sets</c>.</summary>
public readonly record struct SessionSet(DateTime Start, DateTime End);

/// <summary>
/// The calibration of one device recording against one session. <see cref="OffsetSeconds"/> is the device clock minus
/// the timing clock; <see cref="Scale"/> is track metres per device metre. Neither is shown to riders.
/// </summary>
public sealed record DeviceCalibrationResult(
    bool SpeedAvailable,
    double OffsetSeconds,
    double? Scale,
    double? MedianLapError,
    int LapsChecked,
    int IntervalsMatched,
    int IntervalsTotal,
    IReadOnlyList<PinnedSample> Samples,
    IReadOnlyList<double?> ExtraDistanceRatios,
    IReadOnlyList<double?> DevelopmentMetres);

/// <summary>
/// Lines a rider's device recording up with the session's passings (api/device-recording-contract.md "Calibration";
/// the phase 0 prototype of docs/garmin-connect-plan.md): finds the device's clock offset and the wheel scale, checks
/// them per lap against a local scale, and pins the device distance to every passing. Passing times are never rounded:
/// the pinned series is evaluated at the device's own seconds, shifted by the offset. Pure: no storage, no clock.
/// </summary>
public static class DeviceCalibration
{
    /// <summary>The clock offset is searched this far either way (seconds).</summary>
    public const double SearchSeconds = 60;
    public const double CoarseStep = 0.1;
    public const double FineStep = 0.01;
    /// <summary>Device distance across a gap longer than this (auto-pause, dropout) gives no value (seconds).</summary>
    public const double MaxDeviceGapSeconds = 5;
    /// <summary>The lap when the session's layout gives none (metres).</summary>
    public const double DefaultLapMetres = 250;
    /// <summary>A run of intervals counts as a lap from this share of the lap length.</summary>
    public const double LapShare = 0.98;
    /// <summary>Laps either side in a lap's local scale.</summary>
    public const int LocalLaps = 2;
    public const double MinScale = 0.9;
    public const double MaxScale = 1.1;
    /// <summary>Speed is accepted when the median lap error against the local scale is under this.</summary>
    public const double MaxMedianLapError = 0.02;
    /// <summary>A lap with a larger error against its local scale falls back to constant speed between its passings.</summary>
    public const double MaxLapError = 0.05;
    /// <summary>The share of moving intervals that must have device distance.</summary>
    public const double MinIntervalCoverage = 0.5;
    /// <summary>The fewest intervals with device distance a scale is fitted over.</summary>
    public const int MinPairs = 5;
    /// <summary>A recording with fewer distance records, or less distance, than this has no usable wheel distance.</summary>
    public const int MinDistanceRecords = 10;
    public const double MinDeviceDistanceMetres = 50;
    /// <summary>The gear is read over stretches this long (seconds), so whole-number cadence rounds off.</summary>
    public const int GearWindowSeconds = 10;
    /// <summary>Cadence under this is starting or stopping, not a steady gear (revolutions per minute).</summary>
    public const int MinGearCadence = 40;
    /// <summary>The fewest stretches a set's gear is read from.</summary>
    public const int MinGearWindows = 10;
    /// <summary>The middle half of a set's stretches must agree this well, else it is not one fixed gear.</summary>
    public const double MaxGearSpread = 0.08;
    /// <summary>The wheel's distance is trusted for the gear unless the rolling laps put it further off than this: the
    /// line ridden moves their scale by a percent or two between sessions, a wrong wheel size by more.</summary>
    public const double MaxWheelError = 0.03;

    private static double MovingPauseSeconds => SessionBuilder.MovingPause.TotalSeconds;

    private sealed record Lap(int FirstInterval, int LastInterval, double Start, double End, double Track, double Device)
    {
        public double LocalScale { get; set; }
        public double LocalError { get; set; }
    }

    /// <summary>
    /// Calibrates <paramref name="records"/> against the session's <paramref name="samples"/> and returns its samples
    /// inside the session window, pinned, and the distance over the measuring line per set of <paramref name="sets"/>.
    /// </summary>
    /// <param name="lapMetres">The layout's closed-loop length; <see cref="DefaultLapMetres"/> when unknown.</param>
    public static DeviceCalibrationResult Calibrate(IReadOnlyList<TimingInterval> samples, IReadOnlyList<DeviceRecord> records,
        IReadOnlyList<SessionSet> sets, double? lapMetres = null)
    {
        var lap = lapMetres is { } given && double.IsFinite(given) && given > 0 ? given : DefaultLapMetres;
        var sortedRecords = records.OrderBy(r => r.Time).ToArray();
        var passings = Passings(samples);
        if (passings.Count == 0)
            return new(false, 0, null, null, 0, 0, 0, [], sets.Select(_ => (double?)null).ToList(), sets.Select(_ => (double?)null).ToList());

        var origin = passings[0].Time;
        double Seconds(DateTime time) => (time - origin).Ticks / (double)TimeSpan.TicksPerSecond;
        var pt = passings.Select(p => Seconds(p.Time)).ToArray();
        var pd = passings.Select(p => p.Distance).ToArray();
        var moving = Enumerable.Range(0, Math.Max(0, pt.Length - 1))
            .Select(i => pt[i + 1] - pt[i] is > 0 and var gap && gap < MovingPauseSeconds && pd[i + 1] > pd[i]).ToArray();
        var intervals = Enumerable.Range(0, moving.Length).Where(i => moving[i]).ToArray();

        var wheel = sortedRecords.Where(r => r.DistanceMetres is { } d && double.IsFinite(d)).ToArray();
        var dt = wheel.Select(r => Seconds(r.Time)).ToArray();
        var dd = wheel.Select(r => r.DistanceMetres!.Value).ToArray();

        double offset = 0;
        double? scale = null;
        double? medianLapError = null;
        var matched = 0;
        var accepted = false;
        var laps = new List<Lap>();
        if (wheel.Length >= MinDistanceRecords && dd[^1] - dd[0] >= MinDeviceDistanceMetres)
        {
            (double Delta, double K, double Rel, int Pairs)? best = null;
            var steps = (int)Math.Round(SearchSeconds / CoarseStep);
            for (var i = -steps; i <= steps; i++)
            {
                var delta = i * CoarseStep;
                if (FitScale(intervals, pt, pd, dt, dd, delta) is { } fit && (best is null || fit.Rel < best.Value.Rel))
                    best = (delta, fit.K, fit.Rel, fit.Pairs);
            }
            if (best is { } coarse)
            {
                for (var i = -10; i <= 10; i++)
                {
                    var delta = Math.Round(coarse.Delta + i * FineStep, 2);
                    if (FitScale(intervals, pt, pd, dt, dd, delta) is { } fit && fit.Rel < best.Value.Rel)
                        best = (delta, fit.K, fit.Rel, fit.Pairs);
                }
                (offset, var k, _, matched) = best.Value;
                scale = k;
                laps = LapRuns(intervals, pt, pd, dt, dd, offset, lap);
                for (var i = 0; i < laps.Count; i++)
                {
                    var near = laps.Skip(Math.Max(0, i - LocalLaps)).Take(Math.Min(laps.Count, i + LocalLaps + 1) - Math.Max(0, i - LocalLaps));
                    var local = LeastSquares(near.Select(l => (l.Track, l.Device)));
                    laps[i].LocalScale = local;
                    laps[i].LocalError = Math.Abs(laps[i].Track - local * laps[i].Device) / laps[i].Track;
                }
                if (laps.Count > 0)
                {
                    var errors = laps.Select(l => l.LocalError).Order().ToArray();
                    medianLapError = errors[errors.Length / 2];
                }
                accepted = k is >= MinScale and <= MaxScale && medianLapError < MaxMedianLapError
                    && matched >= MinIntervalCoverage * intervals.Length;
            }
        }

        // A rejected fit says nothing reliable about the clock either: the device's own clock is the better guess.
        if (!accepted) offset = 0;
        var offsetTicks = (long)Math.Round(offset * TimeSpan.TicksPerSecond);
        var fallback = new bool[moving.Length];
        foreach (var l in laps.Where(l => l.LocalError > MaxLapError))
            for (var i = l.FirstInterval; i <= l.LastInterval; i++) fallback[i] = true;

        // The device's own seconds, on the session clock, inside the session window.
        var window = sortedRecords
            .Select(r => (Record: r, Time: r.Time.AddTicks(-offsetTicks)))
            .Where(r => r.Time >= passings[0].Time && r.Time <= passings[^1].Time)
            .ToArray();
        var distance = new double?[window.Length];
        var interval = new int[window.Length];
        for (var j = 0; j < window.Length; j++)
        {
            var t = Seconds(window[j].Time);
            var i = Array.BinarySearch(pt, t);
            i = i >= 0 ? i : ~i - 1;
            i = Math.Clamp(i, 0, Math.Max(0, pt.Length - 2));
            interval[j] = i;
            if (!accepted || pt.Length < 2 || !moving[i]) continue;
            var (t1, t2, d1, d2) = (pt[i], pt[i + 1], pd[i], pd[i + 1]);
            var frac = (t - t1) / (t2 - t1);
            if (!fallback[i] && window[j].Record.DistanceMetres is { } x
                && Interp(dt, dd, t1 + offset) is { } a && Interp(dt, dd, t2 + offset) is { } b && b > a)
                frac = (x - a) / (b - a);
            distance[j] = d1 + (d2 - d1) * Math.Clamp(frac, 0, 1);
        }

        var pinned = new PinnedSample[window.Length];
        for (var j = 0; j < window.Length; j++)
        {
            var (record, time) = window[j];
            double? speed = null;
            if (distance[j] is not null)
            {
                var t = Seconds(time);
                int? previous = j > 0 && distance[j - 1] is not null && t - Seconds(window[j - 1].Time) is > 0 and <= MaxDeviceGapSeconds ? j - 1 : null;
                int? next = j + 1 < window.Length && distance[j + 1] is not null && Seconds(window[j + 1].Time) - t is > 0 and <= MaxDeviceGapSeconds ? j + 1 : null;
                var from = previous ?? j;
                var to = next ?? j;
                if (from != to)
                    speed = (distance[to]!.Value - distance[from]!.Value) / (Seconds(window[to].Time) - Seconds(window[from].Time));
                else
                {
                    var i = interval[j];
                    speed = (pd[i + 1] - pd[i]) / (pt[i + 1] - pt[i]);
                }
            }
            pinned[j] = new PinnedSample(time, distance[j], speed, record.HeartRate, record.Power, record.Cadence, record.Temperature);
        }

        var reference = accepted ? ReferenceScale(laps) : null;
        var ratios = sets.Select(set => reference is { } rolling ? ExtraDistanceRatio(laps, rolling, Seconds(set.Start), Seconds(set.End)) : null).ToList();
        var development = sets.Select(set => reference is { } rolling
            ? Development(wheel, rolling, set.Start.AddTicks(offsetTicks), set.End.AddTicks(offsetTicks)) : null).ToList();
        return new(accepted, offset, scale, medianLapError, laps.Count, matched, intervals.Length, pinned, ratios, development);
    }

    /// <summary>Track metres per wheel metre when riding along the measuring line: the median local scale of the session's
    /// slowest third of laps (rolling). Null without laps.</summary>
    private static double? ReferenceScale(List<Lap> laps)
    {
        if (laps.Count == 0) return null;
        var slowest = laps.OrderBy(l => l.Track / (l.End - l.Start)).Take(Math.Max(1, laps.Count / 3))
            .Select(l => l.LocalScale).Order().ToArray();
        return slowest.Length % 2 == 1
            ? slowest[slowest.Length / 2]
            : (slowest[slowest.Length / 2 - 1] + slowest[slowest.Length / 2]) / 2;
    }

    /// <summary>
    /// The metres ridden per crank revolution between two device times: the median over <see cref="GearWindowSeconds"/>
    /// stretches of unbroken pedalling. It uses the wheel's own distance and not the pinned distance: a rider high on the
    /// banking covers more ground than the measuring line, on the same gear. The rolling laps' scale corrects it only when
    /// the device's wheel size is clearly wrong (<see cref="MaxWheelError"/>). Null with too few stretches or when they
    /// disagree (freewheeling, changing gears, a poor sensor).
    /// </summary>
    private static double? Development(DeviceRecord[] wheel, double reference, DateTime start, DateTime end)
    {
        var values = new List<double>();
        var first = 0; // where the stretch ending at i begins; revolutions[i] - revolutions[first] is its pedalling
        var revolutions = new double[wheel.Length];
        for (var i = 0; i < wheel.Length; i++)
        {
            var gap = i > 0 ? (wheel[i].Time - wheel[i - 1].Time).TotalSeconds : 0;
            var pedalling = wheel[i].Cadence >= MinGearCadence && wheel[i].Time >= start && wheel[i].Time <= end;
            if (i > 0) revolutions[i] = revolutions[i - 1] + (wheel[i].Cadence ?? 0) * gap / 60;
            if (!pedalling) first = i + 1;
            else if (gap > MaxDeviceGapSeconds) first = i;
            while (first < i && (wheel[i].Time - wheel[first + 1].Time).TotalSeconds >= GearWindowSeconds) first++;
            if (first >= i || (wheel[i].Time - wheel[first].Time).TotalSeconds < GearWindowSeconds) continue;
            var turned = revolutions[i] - revolutions[first];
            var rolled = wheel[i].DistanceMetres!.Value - wheel[first].DistanceMetres!.Value;
            if (turned > 0 && rolled > 0) values.Add(rolled / turned);
        }
        if (values.Count < MinGearWindows) return null;
        values.Sort();
        var median = values[values.Count / 2];
        return (values[values.Count * 3 / 4] - values[values.Count / 4]) / median <= MaxGearSpread
            ? median * (Math.Abs(reference - 1) > MaxWheelError ? reference : 1) : null;
    }

    /// <summary>
    /// How much further than the measuring line a set was ridden: the rolling laps' <paramref name="reference"/> scale over
    /// the set's own scale, minus 1. Null with fewer than 2 laps in the set.
    /// </summary>
    private static double? ExtraDistanceRatio(List<Lap> laps, double reference, double start, double end)
    {
        const double epsilon = 1e-6;
        var inSet = laps.Where(l => l.Start >= start - epsilon && l.End <= end + epsilon).ToList();
        if (inSet.Count < 2) return null;
        var set = LeastSquares(inSet.Select(l => (l.Track, l.Device)));
        return set > 0 ? reference / set - 1 : null;
    }

    /// <summary>The session's passings (time, cumulative metres) from its samples; a gap between samples rides no distance.</summary>
    private static List<(DateTime Time, double Distance)> Passings(IReadOnlyList<TimingInterval> samples)
    {
        var passings = new List<(DateTime Time, double Distance)>();
        foreach (var sample in samples.OrderBy(s => s.TimeStart).ThenBy(s => s.TimeEnd))
        {
            if (sample.TimeEnd <= sample.TimeStart || !double.IsFinite(sample.DistanceMetres)) continue;
            if (passings.Count == 0) passings.Add((sample.TimeStart, 0));
            else if (sample.TimeStart < passings[^1].Time) continue; // overlaps the previous sample
            else if (sample.TimeStart > passings[^1].Time) passings.Add((sample.TimeStart, passings[^1].Distance));
            passings.Add((sample.TimeEnd, passings[^1].Distance + Math.Max(0, sample.DistanceMetres)));
        }
        return passings;
    }

    /// <summary>
    /// Least-squares k for track = k × device over the moving intervals at clock offset <paramref name="delta"/>. Both
    /// series are sorted, so the device distance is read with one forward walk (<see cref="Cursor"/>) and nothing is
    /// allocated: this runs about 1,200 times per recording and read.
    /// </summary>
    private static (double K, double Rel, int Pairs)? FitScale(int[] intervals, double[] pt, double[] pd, double[] dt, double[] dd, double delta)
    {
        double sumDD = 0, sumdD = 0, sumdd = 0;
        var pairs = 0;
        var cursor = new Cursor(dt, dd);
        foreach (var i in intervals)
        {
            if (cursor.At(pt[i] + delta) is not { } a || cursor.At(pt[i + 1] + delta) is not { } b || b <= a) continue;
            var d = pd[i + 1] - pd[i];
            var device = b - a;
            sumDD += device * device;
            sumdD += d * device;
            sumdd += d * d;
            pairs++;
        }
        if (pairs < MinPairs) return null;
        var k = sumdD / sumDD;
        // Σ(d − kD)² expanded; with the least-squares k this is Σd² − k·ΣdD.
        var residual = Math.Max(0, sumdd - k * sumdD);
        return (k, Math.Sqrt(residual / sumdd), pairs);
    }

    /// <summary>
    /// <see cref="Interp"/> for non-decreasing <c>x</c>: walks the sorted series forward once instead of searching it
    /// for every value.
    /// </summary>
    private ref struct Cursor(double[] xs, double[] ys)
    {
        private readonly double[] xs = xs;
        private readonly double[] ys = ys;
        private int next;

        public double? At(double x)
        {
            while (next < xs.Length && xs[next] < x) next++;
            if (next < xs.Length && xs[next] == x) return ys[next];
            if (next <= 0 || next >= xs.Length) return null;
            var (x0, x1) = (xs[next - 1], xs[next]);
            if (x1 - x0 > MaxDeviceGapSeconds) return null;
            return ys[next - 1] + (ys[next] - ys[next - 1]) * (x - x0) / (x1 - x0);
        }
    }

    /// <summary>Runs of consecutive moving intervals (no pause between them) of at least one lap, with device distance.</summary>
    private static List<Lap> LapRuns(int[] intervals, double[] pt, double[] pd, double[] dt, double[] dd, double delta, double lap)
    {
        var laps = new List<Lap>();
        int? first = null;
        double run = 0;
        double? previousEnd = null;
        foreach (var i in intervals)
        {
            if (previousEnd is not { } end || Math.Abs(pt[i] - end) > 1e-6)
            {
                first = i;
                run = 0;
            }
            first ??= i;
            run += pd[i + 1] - pd[i];
            previousEnd = pt[i + 1];
            if (run < lap * LapShare) continue;
            var start = pt[first.Value];
            if (Interp(dt, dd, start + delta) is { } a && Interp(dt, dd, pt[i + 1] + delta) is { } b && b > a)
                laps.Add(new Lap(first.Value, i, start, pt[i + 1], run, b - a));
            first = null;
            run = 0;
        }
        return laps;
    }

    private static double LeastSquares(IEnumerable<(double Track, double Device)> pairs)
    {
        double num = 0, den = 0;
        foreach (var (track, device) in pairs)
        {
            num += track * device;
            den += device * device;
        }
        return den > 0 ? num / den : double.NaN;
    }

    /// <summary>The device distance at <paramref name="x"/> seconds, linear between its records; null outside them or across a gap.</summary>
    internal static double? Interp(double[] xs, double[] ys, double x)
    {
        var i = Array.BinarySearch(xs, x);
        if (i >= 0) return ys[i];
        i = ~i;
        if (i <= 0 || i >= xs.Length) return null;
        var (x0, x1) = (xs[i - 1], xs[i]);
        if (x1 - x0 > MaxDeviceGapSeconds) return null;
        return ys[i - 1] + (ys[i] - ys[i - 1]) * (x - x0) / (x1 - x0);
    }
}

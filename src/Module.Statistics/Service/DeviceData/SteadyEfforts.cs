namespace VeloTime.Module.Statistics.Service.DeviceData;

/// <summary>Two consecutive passings of the rider: the course points, the track distance between them (metres) and whether
/// somebody was timed just ahead at the first one (<see cref="SteadyEfforts.ShelterSeconds"/>).</summary>
public readonly record struct SteadyInterval(DateTime Start, DateTime End, double Metres, Guid PointStart, Guid PointEnd, bool Sheltered);

/// <summary>One recording's records in time order on the device's clock, with its calibration against the session.</summary>
/// <param name="OffsetSeconds">The device clock minus the timing clock.</param>
public sealed record SteadyRecording(IReadOnlyList<DeviceRecord> Records, double OffsetSeconds);

/// <summary>A run of whole laps at steady speed and power. SI units.</summary>
/// <param name="DragArea">CdA in m²; null without the rider's weight or the air density.</param>
/// <param name="DragAreaLapMin">The lowest CdA of a single lap.</param>
/// <param name="DragAreaLapMax">The highest CdA of a single lap.</param>
public sealed record SteadyEffort(DateTime Start, DateTime End, int Laps, double DistanceMetres, double Speed, double Power,
    bool Drafting, double? AirDensity, double? DragArea, double? DragAreaLapMin, double? DragAreaLapMax);

/// <summary>Why a session with power has no steady effort: the rule that stood in the way.</summary>
public enum NoSteadyEffort
{
    /// <summary>No whole laps with power.</summary>
    NoLaps,
    /// <summary>Speed or power varied too much, or was too low, for long enough.</summary>
    Uneven,
    /// <summary>Somebody was just ahead some of the time.</summary>
    Traffic,
    /// <summary>The steady laps were ridden higher on the track than the session's other laps.</summary>
    HighLine,
    /// <summary>A derny was on track.</summary>
    Derny,
}

/// <summary>
/// Finds the stretches of steady speed and power in a session and works out the drag area (CdA) of each from an energy
/// balance over whole laps (docs/power-analysis-plan.md). Laps in clear air and laps behind somebody are never mixed, and
/// clear ones are found first. Which laps make an effort does not depend on the rider's weight or the air density, so
/// entering a weight changes the figures and not the stretches. Pure: no storage, no clock.
/// </summary>
public static class SteadyEfforts
{
    /// <summary>Rolling resistance on the track (assumed).</summary>
    public const double RollingResistance = 0.0025;
    /// <summary>The share of the measured power that reaches the wheel (assumed).</summary>
    public const double DrivetrainEfficiency = 0.98;
    /// <summary>Somebody passing the same loop at most this long before the rider shelters them (seconds).</summary>
    public const double ShelterSeconds = 4;

    public const int MinLaps = 6;
    public const double MinDistanceMetres = 1500;
    public const double MinSpeed = 30 / 3.6;
    /// <summary>Standard deviation over mean of the laps' speed, power and CdA.</summary>
    public const double MaxSpeedVariation = 0.015;
    public const double MaxPowerVariation = 0.05;
    public const double MaxDragVariation = 0.05;
    /// <summary>The first and second half's CdA agree within this.</summary>
    public const double MaxHalvesDifference = 0.04;
    /// <summary>How much further than the session's median lap the wheel may roll: riding higher on the track makes CdA too
    /// high. The median is on the measuring line in an ordinary session, whatever wheel size the device is set to; the
    /// rolling laps of <see cref="DeviceCalibration"/> are not, as a rider warming down may cut inside it.</summary>
    public const double MaxExtraDistance = 0.01;
    /// <summary>At most this share of a clear effort's passings, and all but this share of a drafting one's, are sheltered.</summary>
    public const double MaxMixedAir = 0.1;
    public const double MinPowerCoverage = 0.95;
    /// <summary>Device seconds further apart than this are a dropout.</summary>
    public const double MaxPowerGapSeconds = DeviceCalibration.MaxDeviceGapSeconds;

    // Only for choosing the laps, where their size hardly matters.
    private const double NominalMass = 85;
    private const double NominalDensity = 1.2;

    private const double Gravity = 9.81;
    private const double CentreOfMassHeight = 1.1;
    /// <summary>The bends of a 250 m track (metres), scaled with the lap for other tracks.</summary>
    private const double BendRadius = 23;

    /// <summary>One whole lap and its part of the energy balance; <see cref="Air"/> is per unit of air density.</summary>
    private sealed record Lap(DateTime Start, DateTime End, double Metres, double Speed, double Energy, double Air, double Rolling,
        int Passings, int Sheltered, int Recording, double? Wheel, bool Derny)
    {
        public double Kinetic { get; set; }
        /// <summary>Wheel metres over the median lap's, minus 1; null without wheel distance.</summary>
        public double? Extra { get; set; }
        public double Seconds => (End - Start).TotalSeconds;
        public double Power => Energy / Seconds;
        /// <summary>Most of its passings were the other kind of air than the effort's.</summary>
        public bool Other(bool drafting) => 2 * (drafting ? Passings - Sheltered : Sheltered) > Passings;
        public double Work(double mass) => DrivetrainEfficiency * Energy - mass * (RollingResistance * Rolling + Kinetic);
    }

    [Flags]
    private enum Rules { None = 0, Air = 1, Line = 2, Derny = 4, All = Air | Line | Derny }

    /// <param name="intervals">The session's samples in time order.</param>
    /// <param name="recordings">The recordings with power, the preferred one last.</param>
    /// <param name="lapMetres">The layout's closed-loop length.</param>
    /// <param name="mass">Rider, bike and kit in kilograms; null when unknown.</param>
    /// <param name="density">The air density (kg/m³) at a time; null when unknown.</param>
    /// <param name="dernies">The periods a derny was on track.</param>
    public static (IReadOnlyList<SteadyEffort> Efforts, NoSteadyEffort? None) Find(IReadOnlyList<SteadyInterval> intervals,
        IReadOnlyList<SteadyRecording> recordings, double lapMetres, double? mass, Func<DateTime, double?> density,
        IReadOnlyList<(DateTime Start, DateTime End)> dernies)
    {
        var laps = Laps(intervals, recordings.Select(r => new Series(r)).ToList(), lapMetres, dernies);
        if (laps.Count == 0) return ([], NoSteadyEffort.NoLaps);
        var used = new bool[laps.Count];
        var found = Search(laps, used, lapMetres, drafting: false, Rules.All)
            .Concat(Search(laps, used, lapMetres, drafting: true, Rules.All))
            .OrderBy(b => b.Laps[0].Start)
            .Select(b => Effort(b.Laps, b.Drafting, mass, density)).ToList();
        if (found.Count > 0) return (found, null);

        bool Any(Rules rules) => Search(laps, new bool[laps.Count], lapMetres, false, rules).Count > 0
            || Search(laps, new bool[laps.Count], lapMetres, true, rules).Count > 0;
        // The one rule that stands in the way, else, when it takes more than one, the first that does so on its own.
        return ([], !Any(Rules.None) ? NoSteadyEffort.Uneven
            : Any(Rules.All & ~Rules.Derny) ? NoSteadyEffort.Derny
            : Any(Rules.All & ~Rules.Air) ? NoSteadyEffort.Traffic
            : Any(Rules.All & ~Rules.Line) ? NoSteadyEffort.HighLine
            : !Any(Rules.Derny) ? NoSteadyEffort.Derny
            : !Any(Rules.Line) ? NoSteadyEffort.HighLine
            : NoSteadyEffort.Traffic);
    }

    private static SteadyEffort Effort(List<Lap> laps, bool drafting, double? mass, Func<DateTime, double?> density)
    {
        var (start, end) = (laps[0].Start, laps[^1].End);
        var metres = laps.Sum(l => l.Metres);
        var seconds = laps.Sum(l => l.Seconds);
        var air = laps.Select(l => density(l.Start + (l.End - l.Start) / 2)).ToList();
        var known = air.All(a => a is > 0);
        double? drag = null, low = null, high = null;
        if (known && mass is { } kilograms)
        {
            drag = laps.Sum(l => l.Work(kilograms)) / laps.Zip(air).Sum(l => l.First.Air * l.Second!.Value);
            var each = laps.Zip(air).Select(l => l.First.Work(kilograms) / (l.First.Air * l.Second!.Value)).ToList();
            (low, high) = (each.Min(), each.Max());
        }
        return new SteadyEffort(start, end, laps.Count, metres, metres / seconds, laps.Sum(l => l.Energy) / seconds, drafting,
            known ? air.Average() : null, drag, low, high);
    }

    /// <summary>Runs of consecutive unused laps that keep the rules, each grown lap by lap until one breaks; marks them used.
    /// A lap mostly in the other kind of air can be inside a run (overtaking) but not first or last in it, where it belongs
    /// to what came before or after.</summary>
    private static List<(List<Lap> Laps, bool Drafting)> Search(List<Lap> laps, bool[] used, double lapMetres, bool drafting, Rules rules)
    {
        var fewest = Math.Max(MinLaps, (int)Math.Ceiling(MinDistanceMetres / lapMetres));
        var found = new List<(List<Lap>, bool)>();
        for (var i = 0; i + fewest <= laps.Count;)
        {
            var n = 1;
            bool Next() => i + n < laps.Count && !used[i + n] && laps[i + n].Start == laps[i + n - 1].End;
            while (!used[i] && n < fewest && Next()) n++;
            bool Other(int lap) => rules.HasFlag(Rules.Air) && laps[lap].Other(drafting);
            if (used[i] || n < fewest || Other(i) || !Steady(laps.GetRange(i, n), drafting, rules)) { i++; continue; }
            var whole = Other(i + n - 1) ? 0 : n;
            while (Next() && Steady(laps.GetRange(i, n + 1), drafting, rules))
                if (!Other(i + n++)) whole = n;
            if (whole == 0) { i++; continue; }
            n = whole;
            found.Add((laps.GetRange(i, n), drafting));
            Array.Fill(used, true, i, n);
            i += n;
        }
        return found;
    }

    private static bool Steady(List<Lap> laps, bool drafting, Rules rules)
    {
        static double Drag(IEnumerable<Lap> part)
        {
            double work = 0, air = 0;
            foreach (var lap in part) (work, air) = (work + lap.Work(NominalMass), air + lap.Air * NominalDensity);
            return work / air;
        }

        if (laps.Any(l => l.Speed < MinSpeed || l.Recording != laps[0].Recording)) return false;
        if (rules.HasFlag(Rules.Derny) && laps.Any(l => l.Derny)) return false;
        if (rules.HasFlag(Rules.Air))
        {
            var share = laps.Sum(l => l.Sheltered) / (double)laps.Sum(l => l.Passings);
            if (drafting ? share < 1 - MaxMixedAir : share > MaxMixedAir) return false;
        }
        if (rules.HasFlag(Rules.Line) && laps.Average(l => l.Extra) > MaxExtraDistance) return false;
        if (!(Variation(laps.Select(l => l.Speed)) <= MaxSpeedVariation && Variation(laps.Select(l => l.Power)) <= MaxPowerVariation
              && Variation(laps.Select(l => Drag([l]))) <= MaxDragVariation)) return false;
        var half = laps.Count / 2;
        return Math.Abs(Drag(laps.Take(half)) / Drag(laps.TakeLast(half)) - 1) <= MaxHalvesDifference;
    }

    /// <summary>Standard deviation over mean; infinite when the mean is not positive.</summary>
    private static double Variation(IEnumerable<double> values)
    {
        var all = values.ToList();
        var mean = all.Average();
        return mean > 0 ? Math.Sqrt(all.Sum(v => (v - mean) * (v - mean)) / all.Count) / mean : double.PositiveInfinity;
    }

    /// <summary>The whole laps with power, from the course point that gives the most of them.</summary>
    private static List<Lap> Laps(IReadOnlyList<SteadyInterval> intervals, List<Series> recordings, double lapMetres,
        IReadOnlyList<(DateTime Start, DateTime End)> dernies)
    {
        List<(int First, int Last)> best = [];
        foreach (var point in intervals.Select(i => i.PointStart).Distinct())
        {
            var spans = Spans(intervals, point, lapMetres);
            if (spans.Count > best.Count) best = spans;
        }
        var laps = new List<Lap>();
        foreach (var (first, last) in best)
            if (LapOf(intervals, first, last, recordings, lapMetres, dernies) is { } lap)
                laps.Add(lap);
        foreach (var recording in laps.Where(l => l.Wheel is not null).GroupBy(l => l.Recording))
        {
            var median = recording.Select(l => l.Wheel!.Value / l.Metres).Order().ElementAt(recording.Count() / 2);
            foreach (var lap in recording) lap.Extra = lap.Wheel!.Value / lap.Metres / median - 1;
        }
        // The speed at a lap line is the mean of the laps either side of it.
        for (var i = 0; i < laps.Count; i++)
        {
            var before = i > 0 && laps[i - 1].End == laps[i].Start ? laps[i - 1].Speed : laps[i].Speed;
            var after = i + 1 < laps.Count && laps[i + 1].Start == laps[i].End ? laps[i + 1].Speed : laps[i].Speed;
            var (from, to) = ((before + laps[i].Speed) / 2, (laps[i].Speed + after) / 2);
            laps[i].Kinetic = (to * to - from * from) / 2;
        }
        return laps;
    }

    /// <summary>The runs of intervals from one passing of <paramref name="point"/> to the next that measure one lap.</summary>
    private static List<(int First, int Last)> Spans(IReadOnlyList<SteadyInterval> intervals, Guid point, double lapMetres)
    {
        var spans = new List<(int, int)>();
        int? first = null;
        double metres = 0;
        for (var i = 0; i < intervals.Count; i++)
        {
            if (i > 0 && intervals[i].Start != intervals[i - 1].End) first = null;
            if (intervals[i].PointStart == point) (first, metres) = (i, 0);
            metres += intervals[i].Metres;
            if (first is { } start && intervals[i].PointEnd == point && Math.Abs(metres / lapMetres - 1) < 0.01) spans.Add((start, i));
        }
        return spans;
    }

    private static Lap? LapOf(IReadOnlyList<SteadyInterval> intervals, int first, int last, List<Series> recordings, double lapMetres,
        IReadOnlyList<(DateTime Start, DateTime End)> dernies)
    {
        var (start, end) = (intervals[first].Start, intervals[last].End);
        var seconds = (end - start).TotalSeconds;
        if (seconds <= 0) return null;
        var from = recordings.FindLastIndex(r => r.Coverage(start, end) >= MinPowerCoverage);
        if (from < 0) return null;

        double metres = 0, cubes = 0;
        var sheltered = 0;
        for (var i = first; i <= last; i++)
        {
            var part = (intervals[i].End - intervals[i].Start).TotalSeconds;
            if (part <= 0) return null;
            metres += intervals[i].Metres;
            cubes += Math.Pow(intervals[i].Metres / part, 3) * part;
            if (intervals[i].Sheltered) sheltered++;
        }
        var speed = metres / seconds;
        var radius = BendRadius * lapMetres / 250;
        var bends = 2 * Math.PI * radius / lapMetres;
        var (centre, load) = Lean(speed, radius);
        // The bends slow the centre of mass, and speed changes inside the lap cost more than the mean speed says.
        var air = 0.5 * cubes * (bends * Math.Pow(centre / speed, 3) + 1 - bends);
        var rolling = Gravity * metres * (bends * load + 1 - bends);
        return new Lap(start, end, metres, speed, recordings[from].Energy(start, end), air, rolling, last - first + 1, sheltered, from,
            recordings[from].Wheel(start, end), dernies.Any(d => d.Start <= end && d.End >= start));
    }

    /// <summary>The speed of the centre of mass and the extra tyre load in a bend: the rider leans inside the wheels.</summary>
    private static (double Speed, double Load) Lean(double speed, double radius)
    {
        var angle = Math.Atan(speed * speed / (radius * Gravity));
        var centre = speed;
        for (var i = 0; i < 8; i++)
        {
            var inside = radius - CentreOfMassHeight * Math.Sin(angle);
            centre = speed * inside / radius;
            angle = Math.Atan(centre * centre / (inside * Gravity));
        }
        return (centre, 1 / Math.Cos(angle));
    }

    /// <summary>A recording's power and wheel distance, read between two times of the session's clock.</summary>
    private sealed class Series
    {
        private readonly DateTime origin;
        private readonly double offset;
        private readonly double[] times, power, wheelTimes, wheel;

        public Series(SteadyRecording recording)
        {
            origin = recording.Records.Count > 0 ? recording.Records[0].Time : default;
            offset = recording.OffsetSeconds;
            var powered = recording.Records.Where(r => r.Power is not null).ToArray();
            times = powered.Select(r => (r.Time - origin).TotalSeconds).ToArray();
            power = powered.Select(r => (double)r.Power!.Value).ToArray();
            var rolled = recording.Records.Where(r => r.DistanceMetres is { } d && double.IsFinite(d)).ToArray();
            wheelTimes = rolled.Select(r => (r.Time - origin).TotalSeconds).ToArray();
            wheel = rolled.Select(r => r.DistanceMetres!.Value).ToArray();
        }

        private double Seconds(DateTime time) => (time - origin).TotalSeconds + offset;

        /// <summary>Each record's power holds from the record before it, or for its own second after a dropout.</summary>
        private (double Joules, double Covered) Sum(DateTime start, DateTime end)
        {
            var (from, to) = (Seconds(start), Seconds(end));
            double joules = 0, covered = 0;
            var i = Array.BinarySearch(times, from);
            for (i = i < 0 ? ~i : i; i < times.Length; i++)
            {
                var since = i > 0 && times[i] - times[i - 1] <= MaxPowerGapSeconds ? times[i - 1] : times[i] - 1;
                if (since >= to) break;
                var held = Math.Max(0, Math.Min(to, times[i]) - Math.Max(from, since));
                joules += power[i] * held;
                covered += held;
            }
            return (joules, covered);
        }

        /// <summary>The energy measured between two times (J), with the odd missing second at the mean power.</summary>
        public double Energy(DateTime start, DateTime end)
        {
            var (joules, covered) = Sum(start, end);
            return joules / covered * (end - start).TotalSeconds;
        }

        public double Coverage(DateTime start, DateTime end) => Sum(start, end).Covered / (end - start).TotalSeconds;

        public double? Wheel(DateTime start, DateTime end) =>
            DeviceCalibration.Interp(wheelTimes, wheel, Seconds(start)) is { } a
            && DeviceCalibration.Interp(wheelTimes, wheel, Seconds(end)) is { } b && b > a ? b - a : null;
    }
}

using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export;

/// <summary>
/// Builds an <see cref="ExportActivity"/> from a riding session and its samples (docs/session-export-plan.md
/// "Activity mapping"). Samples of <see cref="MovingPause"/> or more are track exits: they stop the timer and end the
/// current lap, the same rule as the session's moving time.
/// <para>
/// Laps start and end where the rider passes a lap point (api/export-contract.md "Laps"): the course points asked for, or
/// by default the layout's lap line. The stretches before the first and after the last lap point of a set are laps of their
/// own, so the laps always add up to the riding. By default, one missed read of the lap line gives a double lap; where the
/// lap line is not read for longer (its loop is down or missing, or the course is unknown), laps are full closed-loop
/// lengths until it is read again; when that length is unknown too, each sample is a lap.
/// </para>
/// <para>
/// With an <see cref="ExportCourse"/> that places every moving sample on a layout outline, the records carry map
/// positions (docs/track-map-plan.md "Export with positions"): one every <see cref="PositionInterval"/> inside each
/// moving sample, at the sample's constant speed from its start point, plus each passing at its course point. Distances
/// stay the samples' (not the drawn line's). Pauses get no points in between. When any moving sample can't be placed,
/// the activity has no positions at all.
/// </para>
/// <para>
/// With device data (api/export-contract.md "Device data"), timing stays the source of truth for laps, distance, moving
/// time and pauses. Each device second inside the session becomes a record between the passings, carrying its heart rate,
/// power and cadence: at the pinned distance and speed when the recording's speed was accepted, else interpolated between
/// the passings; in a pause at the pause's start distance without speed or position. Position points a device second
/// covers (within half a second) are left out, and each passing takes the values of the nearest device second within
/// <see cref="DeviceMatch"/>.
/// </para>
/// <para>
/// The temperature is the track's when it was measured there; else the device's own, per device second (api/export-contract.md
/// "Conditions").
/// </para>
/// </summary>
public static class ExportActivityBuilder
{
    /// <summary>The moving-time rule of the session pages and Statistics' SessionBuilder.</summary>
    public static readonly TimeSpan MovingPause = TimeSpan.FromMinutes(2);

    /// <summary>Without a lap point, a lap closes once its distance reaches this share of the lap length (timing points are
    /// not exact).</summary>
    internal const double LapCompletion = 0.98;

    /// <summary>Laps run on over this many missed reads of the lap line in a row; over more, full lengths are counted.</summary>
    internal const int MissedLapLines = 1;

    /// <summary>Time between position points inside a sample (1 Hz, like a GPS head unit).</summary>
    public static readonly TimeSpan PositionInterval = TimeSpan.FromSeconds(1);

    /// <summary>A passing takes heart rate, power and cadence from the nearest device second this close.</summary>
    public static readonly TimeSpan DeviceMatch = TimeSpan.FromSeconds(2);

    /// <param name="session">The session.</param>
    /// <param name="samples">Its samples (passing to passing).</param>
    /// <param name="course">The facility's layouts, for map positions and the lap line.</param>
    /// <param name="device">The session's device data; null or without recordings, the activity is as without it.</param>
    /// <param name="lapPoints">The course points that start a new lap; null, empty, or none of
    /// them passed in the session, for the layout's lap line.</param>
    /// <param name="conditions">The conditions during the session, for its temperature; null when there are none.</param>
    public static ExportActivity Build(RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples, ExportCourse? course = null,
        SessionDeviceDataDTO? device = null, IReadOnlyCollection<Guid>? lapPoints = null,
        RiderSessionConditionsDTO? conditions = null)
    {
        var ordered = samples.Samples.OrderBy(s => s.TimeStart).ThenBy(s => s.TimeEnd).ToList();
        var placed = course is not null && Placeable(ordered, course);
        ExportPosition? Place(RiderSessionSampleDTO sample, Guid? pointId, double distance) =>
            placed && LayoutOf(sample, course!) is { } layout && pointId is { } point
                ? course!.Locate(layout, sample.TimeStart, point, distance)
                : null;

        var start = ordered.Count > 0 ? ordered[0].TimeStart.ToUniversalTime() : session.TimeStart.ToUniversalTime();
        var records = new List<ExportRecord> { new(start, 0, null, ordered.Count > 0 ? Place(ordered[0], ordered[0].CoursePointStartId, 0) : null) };
        var laps = new List<ExportLap>();
        var pauses = new List<ExportPause>();
        var distance = 0d;
        var timer = TimeSpan.Zero;
        double? maxSpeed = null;

        DateTimeOffset? lapStart = null;
        var lapDistance = 0d;
        var lapMax = 0d;

        void CloseLap(DateTimeOffset end)
        {
            if (lapStart is { } begin && end > begin)
                laps.Add(new ExportLap(begin, end, lapDistance, lapMax));
            lapStart = null;
            lapDistance = 0;
            lapMax = 0;
        }

        // Points this session never passed (another layout, or a loop that is gone) can't split it: use the lap line.
        var chosen = lapPoints is { Count: > 0 } && ordered.Any(sample =>
                sample.CoursePointStartId is { } from && lapPoints.Contains(from) || sample.CoursePointEndId is { } to && lapPoints.Contains(to))
            ? lapPoints.ToHashSet() : null;
        bool IsLapPoint(RiderSessionSampleDTO sample, Guid? pointId) => pointId is { } point && (chosen?.Contains(point)
            ?? (sample.CourseLayoutId is { } layout && course?.LapLine(layout, sample.TimeStart) == point));
        // Metres from each sample's start to the next lap point passed before the next pause; infinite when there is none.
        var ahead = new double[ordered.Count];
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            var next = i + 1 < ordered.Count ? ordered[i + 1] : null;
            ahead[i] = ordered[i].Duration >= MovingPause ? double.PositiveInfinity
                : ordered[i].DistanceMetres + (IsLapPoint(ordered[i], ordered[i].CoursePointEndId) ? 0
                    : next is null || next.Duration >= MovingPause ? double.PositiveInfinity
                    : IsLapPoint(next, next.CoursePointStartId) ? 0 : ahead[i + 1]);
        }
        // By default, laps are counted in full lengths while the lap line is not read (see the class remarks).
        var counting = false;

        for (var index = 0; index < ordered.Count; index++)
        {
            var sample = ordered[index];
            var sampleStart = sample.TimeStart.ToUniversalTime();
            var sampleEnd = sample.TimeEnd.ToUniversalTime();
            distance += sample.DistanceMetres;
            if (sample.Duration >= MovingPause)
            {
                CloseLap(sampleStart);
                counting = false;
                pauses.Add(new ExportPause(sampleStart, sampleEnd, sample.DistanceMetres));
                records.Add(new ExportRecord(sampleEnd, distance, null, Place(sample, sample.CoursePointEndId, 0)));
                continue;
            }

            timer += sample.Duration;
            maxSpeed = Math.Max(maxSpeed ?? 0, sample.Speed);
            if (placed && sample.Duration > TimeSpan.Zero)
            {
                // Between the passings the rider moves at the sample's constant speed from its start point.
                var before = distance - sample.DistanceMetres;
                // Riding starts at the sample's start point: give an unplaced pause end its position, or add a start
                // record after a gap, so the lap and the track begin where the rider set off.
                var startPosition = Place(sample, sample.CoursePointStartId, 0);
                // Open courses can be ridden backwards: positions then run from the start point towards the lap line,
                // while the exported distance keeps growing.
                var direction = Direction(sample, course!);
                if (records[^1].Time == sampleStart && records[^1].Position is null)
                    records[^1] = records[^1] with { Position = startPosition };
                else if (records[^1].Time < sampleStart)
                    records.Add(new ExportRecord(sampleStart, before, null, startPosition));
                for (var at = sampleStart + PositionInterval; at < sampleEnd; at += PositionInterval)
                {
                    var along = sample.DistanceMetres * ((at - sampleStart) / sample.Duration);
                    records.Add(new ExportRecord(at, before + along, sample.Speed, Place(sample, sample.CoursePointStartId, along * direction),
                        Source: ExportRecordSource.Position));
                }
            }
            records.Add(new ExportRecord(sampleEnd, distance, sample.Speed, Place(sample, sample.CoursePointEndId, 0)));

            // A passing between samples Statistics could not join shows only as this sample's start: the lap ended with the
            // riding before it.
            if (index > 0 && IsLapPoint(sample, sample.CoursePointStartId))
            {
                CloseLap(ordered[index - 1].TimeEnd.ToUniversalTime());
                counting = false;
            }
            var loop = sample.ClosedLoopDistanceMetres is > 0 and var length ? length : (double?)null;
            if (lapStart is null && chosen is null && loop is { } full)
                counting = ahead[index] > full * (counting ? 2 - LapCompletion : MissedLapLines + 2 - LapCompletion);
            lapStart ??= sampleStart;
            lapDistance += sample.DistanceMetres;
            lapMax = Math.Max(lapMax, sample.Speed);
            if (chosen is null && loop is null) CloseLap(sampleEnd);
            else if (IsLapPoint(sample, sample.CoursePointEndId))
            {
                CloseLap(sampleEnd);
                counting = false;
            }
            else if (counting && lapDistance >= loop * LapCompletion) CloseLap(sampleEnd);
        }

        var end = ordered.Count > 0 ? ordered[^1].TimeEnd.ToUniversalTime() : session.TimeEnd.ToUniversalTime();
        CloseLap(end);
        ExportDeviceTotals? totals = null;
        var temperature = MeasuredTemperature(conditions);
        if (device is { Recordings.Count: > 0, Samples.Count: > 0 } && ordered.Count > 0
            && Merge(records, ordered, device.Samples, start, end, placed ? course : null) is { } merged)
        {
            records = temperature is null ? merged : merged.Select(record => record with { Temperature = null }).ToList();
            laps = laps.Select(lap => lap with
            {
                Device = ExportDeviceTotals.Of(records.Where(record => record.Time >= lap.Start && record.Time <= lap.End))
            }).ToList();
            totals = ExportDeviceTotals.Of(records);
        }
        return new ExportActivity(session.Id, start, end, timer, distance, maxSpeed, records, laps, pauses, samples.Truncated, session.Sport, totals,
            temperature);
    }

    /// <summary>The temperature at the track: a sensor's, or outdoors the weather data's. Not a hall's typical value, which
    /// says nothing about the day, and never the weather outside a hall.</summary>
    private static double? MeasuredTemperature(RiderSessionConditionsDTO? conditions) =>
        conditions is { Temperature: { } kelvin, TemperatureSource: { } source } && double.IsFinite(kelvin)
        && (source == ExportActivityText.SensorTemperature
            || source != ExportActivityText.TypicalTemperature && conditions.Environment == ExportActivityText.OutdoorEnvironment)
            ? kelvin : null;

    /// <summary>
    /// The records with the device seconds strictly inside the session merged in (see the class remarks), in time order
    /// with a passing before any other record at the same time; null when no device second is inside the session.
    /// </summary>
    /// <param name="course">The course when the records carry positions, else null.</param>
    private static List<ExportRecord>? Merge(List<ExportRecord> records, IReadOnlyList<RiderSessionSampleDTO> ordered,
        IReadOnlyList<DeviceSampleDTO> deviceSamples, DateTimeOffset start, DateTimeOffset end, ExportCourse? course)
    {
        var seconds = deviceSamples.Select(second => second with { Time = second.Time.ToUniversalTime() })
            .Where(second => second.Time > start && second.Time < end)
            .OrderBy(second => second.Time)
            .ToList();
        if (seconds.Count == 0) return null;
        var times = seconds.Select(second => second.Time).ToList();

        // Distance at each sample's start, summed as the session's distance is.
        var befores = new double[ordered.Count];
        var run = 0d;
        for (var i = 0; i < ordered.Count; i++)
        {
            befores[i] = run;
            run += ordered[i].DistanceMetres;
        }

        var passings = records.Where(record => record.Source == ExportRecordSource.Passing).Select(record => record.Time).ToHashSet();
        var merged = new List<ExportRecord>(records.Count + seconds.Count);
        foreach (var record in records)
        {
            var nearest = Nearest(times, record.Time);
            var gap = (times[nearest] - record.Time).Duration();
            if (record.Source == ExportRecordSource.Position)
            {
                // A device second covers this point.
                if (gap < PositionInterval / 2) continue;
                merged.Add(record);
            }
            else if (gap <= DeviceMatch)
            {
                var second = seconds[nearest];
                merged.Add(record with { HeartRate = second.HeartRate, Power = second.Power, Cadence = second.Cadence, Temperature = second.Temperature });
            }
            else merged.Add(record);
        }

        var index = 0;
        foreach (var second in seconds)
        {
            if (passings.Contains(second.Time)) continue;
            while (index < ordered.Count - 1 && ordered[index].TimeEnd.ToUniversalTime() <= second.Time) index++;
            var sample = ordered[index];
            var sampleStart = sample.TimeStart.ToUniversalTime();
            var before = befores[index];
            double at = before;
            double? speed = null;
            ExportPosition? position = null;
            // In a gap between samples or a pause the timer is stopped: no speed, and no position.
            if (sampleStart <= second.Time && sample.Duration < MovingPause && sample.Duration > TimeSpan.Zero)
            {
                var along = second.DistanceMetres is { } pinned && double.IsFinite(pinned)
                    ? Math.Clamp(pinned - before, 0, Math.Max(0, sample.DistanceMetres))
                    : sample.DistanceMetres * ((second.Time - sampleStart) / sample.Duration);
                at = before + along;
                speed = second.DistanceMetres is not null && second.Speed is { } pinnedSpeed && double.IsFinite(pinnedSpeed)
                    ? pinnedSpeed : sample.Speed;
                if (course is not null && LayoutOf(sample, course) is { } layout && sample.CoursePointStartId is { } point)
                    position = course.Locate(layout, sample.TimeStart, point, along * Direction(sample, course));
            }
            merged.Add(new ExportRecord(second.Time, at, speed, position, second.HeartRate, second.Power, second.Cadence,
                ExportRecordSource.Device, second.Temperature));
        }
        return merged.OrderBy(record => record.Time).ThenBy(record => record.Source == ExportRecordSource.Passing ? 0 : 1).ToList();
    }

    /// <summary>The index of the time in <paramref name="times"/> (sorted, not empty) nearest to <paramref name="time"/>.</summary>
    private static int Nearest(List<DateTimeOffset> times, DateTimeOffset time)
    {
        var index = times.BinarySearch(time);
        if (index >= 0) return index;
        index = ~index;
        if (index == 0) return 0;
        if (index == times.Count) return times.Count - 1;
        return time - times[index - 1] <= times[index] - time ? index - 1 : index;
    }

    /// <summary>Open courses can be ridden backwards: positions then run from the start point towards the lap line.</summary>
    private static int Direction(RiderSessionSampleDTO sample, ExportCourse course) =>
        LayoutOf(sample, course) is { } layoutId && sample.CoursePointStartId is { } from && sample.CoursePointEndId is { } to
            ? course.Direction(layoutId, sample.TimeStart, from, to) : 1;

    /// <summary>Every moving sample's start and end course points lie on a layout outline (no half-mapped tracks).</summary>
    private static bool Placeable(IReadOnlyList<RiderSessionSampleDTO> samples, ExportCourse course)
    {
        var moving = samples.Where(sample => sample.Duration < MovingPause).ToList();
        return moving.Count > 0 && moving.All(sample => LayoutOf(sample, course) is { } layout
            && course.Locate(layout, sample.TimeStart, sample.CoursePointStartId!.Value, 0) is not null
            && course.Locate(layout, sample.TimeStart, sample.CoursePointEndId!.Value, 0) is not null);
    }

    /// <summary>The layout a sample lies on: Statistics names it for closed loops; open layouts are found by their points.</summary>
    private static Guid? LayoutOf(RiderSessionSampleDTO sample, ExportCourse course) =>
        sample.CoursePointStartId is { } from && sample.CoursePointEndId is { } to
            ? course.Resolve(sample.CourseLayoutId, sample.TimeStart, from, to)
            : null;
}

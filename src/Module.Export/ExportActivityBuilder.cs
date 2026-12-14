using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export;

/// <summary>
/// Builds an <see cref="ExportActivity"/> from a riding session and its samples (docs/session-export-plan.md
/// "Activity mapping"). Samples of <see cref="MovingPause"/> or more are track exits: they stop the timer and end the
/// current lap, the same rule as the session's moving time. Other samples are grouped into laps of the layout's full
/// closed-loop length; when that length is unknown, each sample is a lap.
/// <para>
/// With an <see cref="ExportCourse"/> that places every moving sample on a layout outline, the records carry map
/// positions (docs/track-map-plan.md "Export with positions"): one every <see cref="PositionInterval"/> inside each
/// moving sample, at the sample's constant speed from its start point, plus each passing at its course point. Distances
/// stay the samples' (not the drawn line's). Pauses get no points in between. When any moving sample can't be placed,
/// the activity has no positions at all.
/// </para>
/// </summary>
public static class ExportActivityBuilder
{
    /// <summary>The moving-time rule of the session pages and Statistics' SessionBuilder.</summary>
    public static readonly TimeSpan MovingPause = TimeSpan.FromMinutes(2);

    /// <summary>A lap closes once its distance reaches this share of the lap length (timing points are not exact).</summary>
    internal const double LapCompletion = 0.98;

    /// <summary>Time between position points inside a sample (1 Hz, like a GPS head unit).</summary>
    public static readonly TimeSpan PositionInterval = TimeSpan.FromSeconds(1);

    public static ExportActivity Build(RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples, ExportCourse? course = null)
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

        foreach (var sample in ordered)
        {
            var sampleStart = sample.TimeStart.ToUniversalTime();
            var sampleEnd = sample.TimeEnd.ToUniversalTime();
            distance += sample.DistanceMetres;
            if (sample.Duration >= MovingPause)
            {
                CloseLap(sampleStart);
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
                var direction = LayoutOf(sample, course!) is { } layoutId && sample.CoursePointStartId is { } from && sample.CoursePointEndId is { } to
                    ? course!.Direction(layoutId, sample.TimeStart, from, to) : 1;
                if (records[^1].Time == sampleStart && records[^1].Position is null)
                    records[^1] = records[^1] with { Position = startPosition };
                else if (records[^1].Time < sampleStart)
                    records.Add(new ExportRecord(sampleStart, before, null, startPosition));
                for (var at = sampleStart + PositionInterval; at < sampleEnd; at += PositionInterval)
                {
                    var along = sample.DistanceMetres * ((at - sampleStart) / sample.Duration);
                    records.Add(new ExportRecord(at, before + along, sample.Speed, Place(sample, sample.CoursePointStartId, along * direction)));
                }
            }
            records.Add(new ExportRecord(sampleEnd, distance, sample.Speed, Place(sample, sample.CoursePointEndId, 0)));

            lapStart ??= sampleStart;
            lapDistance += sample.DistanceMetres;
            lapMax = Math.Max(lapMax, sample.Speed);
            if (sample.ClosedLoopDistanceMetres is not { } loop || loop <= 0 || lapDistance >= loop * LapCompletion)
                CloseLap(sampleEnd);
        }

        var end = ordered.Count > 0 ? ordered[^1].TimeEnd.ToUniversalTime() : session.TimeEnd.ToUniversalTime();
        CloseLap(end);
        return new ExportActivity(session.Id, start, end, timer, distance, maxSpeed, records, laps, pauses, samples.Truncated, session.Sport);
    }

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

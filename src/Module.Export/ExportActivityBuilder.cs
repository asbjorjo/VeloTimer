using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export;

/// <summary>
/// Builds an <see cref="ExportActivity"/> from a riding session and its samples (docs/session-export-plan.md
/// "Activity mapping"). Samples of <see cref="MovingPause"/> or more are track exits: they stop the timer and end the
/// current lap, the same rule as the session's moving time. Other samples are grouped into laps of the layout's full
/// closed-loop length; when that length is unknown, each sample is a lap.
/// </summary>
public static class ExportActivityBuilder
{
    /// <summary>The moving-time rule of the session pages and Statistics' SessionBuilder.</summary>
    public static readonly TimeSpan MovingPause = TimeSpan.FromMinutes(2);

    /// <summary>A lap closes once its distance reaches this share of the lap length (timing points are not exact).</summary>
    internal const double LapCompletion = 0.98;

    public static ExportActivity Build(RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples)
    {
        var ordered = samples.Samples.OrderBy(s => s.TimeStart).ThenBy(s => s.TimeEnd).ToList();
        var start = ordered.Count > 0 ? ordered[0].TimeStart.ToUniversalTime() : session.TimeStart.ToUniversalTime();
        var records = new List<ExportRecord> { new(start, 0, null) };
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
                records.Add(new ExportRecord(sampleEnd, distance, null));
                continue;
            }

            timer += sample.Duration;
            maxSpeed = Math.Max(maxSpeed ?? 0, sample.Speed);
            records.Add(new ExportRecord(sampleEnd, distance, sample.Speed));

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
}

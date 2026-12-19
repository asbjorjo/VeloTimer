using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Sprint breakdowns of results (docs/sprint-breakdown-plan.md), read from the samples (consecutive passings) of each
/// result and the lap before it, for Simple configurations with <see cref="SimpleStatisticsItemConfig.SprintBreakdown"/>
/// switched on. Nothing is stored, so switching it needs no recompute.
/// </summary>
internal static class SprintBreakdown
{
    /// <summary>At most this many results are read per call.</summary>
    internal const int MaxEntries = 500;

    /// <summary>How far before a result's start the lead-in lap is looked for.</summary>
    internal const double LeadInWindowMinutes = 5;

    /// <summary>A lead-in whose distance is further than this from the layout's closed loop is not one lap.</summary>
    private const double LapToleranceMetres = 1;

    /// <summary>Most passing pairs walked back for the lead-in lap.</summary>
    private const int MaxLeadInSamples = 64;

    /// <summary>
    /// Breakdown per entry id, for the entries whose configuration has the switch on. The entries with such a configuration
    /// are read first; then each session's samples are read once, from <see cref="LeadInWindowMinutes"/> before its first
    /// such entry to its last finish, on <c>(transponder, facility, time_end, time_start)</c>, and sliced per entry in memory.
    /// </summary>
    internal static async Task<Dictionary<Guid, StatisticsSprintBreakdownDTO>> ForEntriesAsync(
        StatisticsDbContext storage, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken)
    {
        if (entryIds.Count == 0) return [];
        var ids = entryIds.Distinct().Take(MaxEntries).ToArray();
        var configured = await (
                from entry in storage.Set<StatisticsEntry>().AsNoTracking()
                where ids.Contains(entry.Id)
                join config in storage.Set<SimpleStatisticsItemConfig>().AsNoTracking() on entry.StatisticsItemConfigKey equals config.Key
                where config.SprintBreakdown
                select new { entry.Id, entry.TransponderId, entry.FacilityKey, entry.SessionId, entry.TimeStart, entry.TimeEnd,
                    Points = config.IntermediateCoursePointIds })
            .ToListAsync(cancellationToken);
        if (configured.Count == 0) return [];

        var result = new Dictionary<Guid, StatisticsSprintBreakdownDTO>(configured.Count);
        foreach (var session in configured.GroupBy(entry => (entry.TransponderId, entry.FacilityKey, entry.SessionId)))
        {
            var (transponder, facility, sessionId) = session.Key;
            var from = session.Min(entry => entry.TimeStart).AddMinutes(-LeadInWindowMinutes);
            var to = session.Max(entry => entry.TimeEnd);
            var samples = await storage.Set<Sample>().AsNoTracking()
                .Where(sample => sample.TransponderId == transponder && sample.FacilityKey == facility && sample.SessionId == sessionId
                    && sample.TimeEnd > from && sample.TimeEnd <= to)
                .OrderBy(sample => sample.TimeEnd)
                .Select(sample => new SampleRow(sample.TimeStart, sample.TimeEnd, sample.CoursePointStartId, sample.CoursePointEndId,
                    sample.Distance, sample.ClosedLoopDistanceMetres))
                .ToListAsync(cancellationToken);
            foreach (var entry in session)
            {
                var windowStart = entry.TimeStart.AddMinutes(-LeadInWindowMinutes);
                result[entry.Id] = Compute(entry.TimeStart, entry.TimeEnd, entry.Points,
                    samples.Where(sample => sample.TimeEnd > windowStart && sample.TimeEnd <= entry.TimeEnd));
            }
        }
        return result;
    }

    internal sealed record SampleRow(DateTime TimeStart, DateTime TimeEnd, Guid CoursePointStartId,
        Guid CoursePointEndId, double Distance, double? ClosedLoopDistanceMetres);

    /// <summary>
    /// Builds the breakdown of a result from <paramref name="start"/> to <paramref name="end"/>. The drop-off point is the last of <paramref name="intermediatePoints"/>; without
    /// one there is no first or final part.
    /// </summary>
    internal static StatisticsSprintBreakdownDTO Compute(DateTime start, DateTime end,
        IReadOnlyList<Guid> intermediatePoints, IEnumerable<SampleRow> samples)
    {
        var ordered = samples.OrderBy(sample => sample.TimeEnd).ThenBy(sample => sample.TimeStart).ToList();
        var inside = ordered.Where(sample => sample.TimeEnd > start && sample.TimeEnd <= end).ToList();
        var before = ordered.Where(sample => sample.TimeEnd <= start).Reverse().ToList();

        var entrySample = before.FirstOrDefault(sample => sample.TimeEnd == start);
        var entry = entrySample is not null && Usable(entrySample) ? Segment(entrySample) : null;
        // The lead-in lap ends where the entry segment begins (the finish line on a flying 200 m).
        var leadIn = entrySample is not null && entry is not null
            ? LeadIn(entrySample.TimeStart, entrySample.CoursePointStartId, before.Where(sample => sample.TimeEnd <= entrySample.TimeStart).ToList())
            : null;

        var segments = inside.Select(Segment).ToList();
        StatisticsSprintSegmentDTO? first = null, final = null;
        double? dropOff = null;
        TimeSpan? dropOffTime = null;
        if (intermediatePoints.Count > 0 && Joined(start, end, inside) && inside.All(Usable))
        {
            var dropPoint = intermediatePoints[^1];
            var split = inside.FindIndex(sample => sample.CoursePointEndId == dropPoint && sample.TimeEnd < end);
            if (split >= 0)
            {
                first = Part(inside.Take(split + 1).ToList());
                final = Part(inside.Skip(split + 1).ToList());
                if (first.Speed > 0 && final.Speed > 0)
                {
                    // From distance and time, not the rounded speeds.
                    var firstSpeed = first.DistanceMetres / first.Duration.TotalSeconds;
                    var finalSpeed = final.DistanceMetres / final.Duration.TotalSeconds;
                    dropOff = Math.Round(1 - finalSpeed / firstSpeed, 6);
                    if (Math.Abs(first.DistanceMetres - final.DistanceMetres) <= LapToleranceMetres)
                        dropOffTime = final.Duration - first.Duration;
                }
            }
        }
        return new(leadIn, entry, segments, first, final, dropOff, dropOffTime);
    }

    /// <summary>The samples back from <paramref name="lapEnd"/>, end to start, until one that starts at
    /// <paramref name="lapPoint"/>: one closed loop of the layout when its length is known.</summary>
    private static StatisticsSprintSegmentDTO? LeadIn(DateTime lapEnd, Guid lapPoint, IReadOnlyList<SampleRow> before)
    {
        var expectedEnd = lapEnd;
        var lap = new List<SampleRow>();
        foreach (var sample in before)
        {
            if (sample.TimeEnd > expectedEnd) continue;
            if (sample.TimeEnd < expectedEnd || !Usable(sample) || lap.Count >= MaxLeadInSamples) return null;
            lap.Add(sample);
            if (sample.CoursePointStartId == lapPoint)
            {
                lap.Reverse();
                var part = Part(lap);
                var loop = lap.Select(row => row.ClosedLoopDistanceMetres).FirstOrDefault(metres => metres is > 0);
                return loop is { } metres && Math.Abs(part.DistanceMetres - metres) > LapToleranceMetres ? null : part;
            }
            expectedEnd = sample.TimeStart;
        }
        return null;
    }

    private static bool Usable(SampleRow sample) =>
        sample.TimeEnd > sample.TimeStart && sample.TimeEnd - sample.TimeStart < SessionBuilder.MovingPause
        && double.IsFinite(sample.Distance) && sample.Distance > 0;

    private static bool Joined(DateTime start, DateTime end, IReadOnlyList<SampleRow> inside)
    {
        if (inside.Count == 0 || inside[0].TimeStart != start || inside[^1].TimeEnd != end) return false;
        for (var i = 1; i < inside.Count; i++)
            if (inside[i].TimeStart != inside[i - 1].TimeEnd) return false;
        return true;
    }

    private static StatisticsSprintSegmentDTO Segment(SampleRow sample) => Part([sample]);

    private static StatisticsSprintSegmentDTO Part(IReadOnlyList<SampleRow> samples)
    {
        var distance = samples.Sum(sample => sample.Distance);
        // Parts are passing pairs joined end to start, so their time is from the first passing to the last.
        var duration = samples[^1].TimeEnd - samples[0].TimeStart;
        var speed = duration > TimeSpan.Zero ? distance / duration.TotalSeconds : 0;
        return new(samples[0].CoursePointStartId, samples[^1].CoursePointEndId, Math.Round(distance, 3), duration, Math.Round(speed, 6));
    }
}

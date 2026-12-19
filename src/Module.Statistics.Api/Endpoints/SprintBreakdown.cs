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

    /// <summary>
    /// A lead-in lap counts only up to this many times the effort's own time (owner 2026-12-19: a meaningful effort has no
    /// easy lead-in).
    /// </summary>
    internal const int LeadInThresholdFactor = 2;

    /// <summary>
    /// The longest entry segment the breakdown accepts (shorter than a pause). Samples are read this far before a result's
    /// start for the entry segment, plus <see cref="LeadInThresholdFactor"/> effort times for the lead-in before it.
    /// </summary>
    private static readonly TimeSpan LongestEntry = SessionBuilder.MovingPause;

    /// <summary>A lead-in whose distance is further than this from the layout's closed loop is not one lap.</summary>
    private const double LapToleranceMetres = 1;

    /// <summary>Most passing pairs walked back for the lead-in lap.</summary>
    private const int MaxLeadInSamples = 64;

    /// <summary>
    /// Breakdown per entry id, for the entries whose configuration has the switch on. Two queries: the entries with such a
    /// configuration, then the samples of all of them at once. Each entry needs its session's samples from
    /// <see cref="LongestEntry"/> plus twice its own time before its start to its finish (only the entry with
    /// <paramref name="leadIn"/> off, as on the drop-off trend, which never shows the lead-in); overlapping windows in a session are merged, and the
    /// merged ranges are read on <c>(transponder, facility, time_end, time_start)</c> in one statement and sliced per entry.
    /// </summary>
    internal static async Task<Dictionary<Guid, StatisticsSprintBreakdownDTO>> ForEntriesAsync(
        StatisticsDbContext storage, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken, bool leadIn = true)
    {
        if (entryIds.Count == 0) return [];
        // The cap applies after the configuration filter, so a session full of other items cannot crowd the sprints out.
        var ids = entryIds.Distinct().ToArray();
        var configured = await (
                from entry in storage.Set<StatisticsEntry>().AsNoTracking()
                where ids.Contains(entry.Id)
                join config in storage.Set<SimpleStatisticsItemConfig>().AsNoTracking() on entry.StatisticsItemConfigKey equals config.Key
                where config.SprintBreakdown
                orderby entry.TimeEnd, entry.Id
                select new { entry.Id, entry.TransponderId, entry.FacilityKey, entry.SessionId, entry.TimeStart, entry.TimeEnd,
                    Points = config.IntermediateCoursePointIds })
            .Take(MaxEntries)
            .ToListAsync(cancellationToken);
        if (configured.Count == 0) return [];
        TimeSpan Before(DateTime start, DateTime end) => LongestEntry + (leadIn ? (end - start) * LeadInThresholdFactor : TimeSpan.Zero);

        var ranges = configured
            .GroupBy(entry => (entry.TransponderId, entry.FacilityKey, entry.SessionId))
            .SelectMany(session => Merge(session.Select(entry => (entry.TimeStart - Before(entry.TimeStart, entry.TimeEnd), entry.TimeEnd)))
                .Select(range => new SampleRange(session.Key.TransponderId, session.Key.FacilityKey, session.Key.SessionId, range.From, range.To)))
            .ToList();
        var samples = (await InRanges(storage, ranges)
                .Select(sample => new { sample.TransponderId, sample.FacilityKey, sample.SessionId, Row = new SampleRow(sample.TimeStart,
                    sample.TimeEnd, sample.CoursePointStartId, sample.CoursePointEndId, sample.Distance, sample.ClosedLoopDistanceMetres) })
                .ToListAsync(cancellationToken))
            .ToLookup(sample => (sample.TransponderId, sample.FacilityKey, sample.SessionId), sample => sample.Row);

        return configured.ToDictionary(entry => entry.Id, entry =>
        {
            var effort = entry.TimeEnd - entry.TimeStart;
            var windowStart = entry.TimeStart - Before(entry.TimeStart, entry.TimeEnd);
            return Compute(entry.TimeStart, entry.TimeEnd, entry.Points,
                samples[(entry.TransponderId, entry.FacilityKey, entry.SessionId)]
                    .Where(sample => sample.TimeEnd > windowStart && sample.TimeEnd <= entry.TimeEnd), leadIn ? effort * LeadInThresholdFactor : null);
        });
    }

    private sealed record SampleRange(Guid TransponderId, short FacilityKey, Guid SessionId, DateTime From, DateTime To);

    /// <summary>Time windows <c>(from, to]</c> merged where they overlap or touch, in time order.</summary>
    internal static IReadOnlyList<(DateTime From, DateTime To)> Merge(IEnumerable<(DateTime From, DateTime To)> windows)
    {
        var merged = new List<(DateTime From, DateTime To)>();
        foreach (var window in windows.OrderBy(window => window.From))
        {
            if (merged.Count > 0 && window.From <= merged[^1].To)
                merged[^1] = (merged[^1].From, window.To > merged[^1].To ? window.To : merged[^1].To);
            else
                merged.Add(window);
        }
        return merged;
    }

    /// <summary>
    /// The samples of the ranges' sessions with their end inside a range. On PostgreSQL the ranges go in as five arrays
    /// joined through <c>unnest</c>, so the SQL text and its plan stay the same however many ranges there are; other
    /// providers (the SQLite test host) get one OR term per range.
    /// </summary>
    private static IQueryable<Sample> InRanges(StatisticsDbContext storage, IReadOnlyList<SampleRange> ranges)
    {
        if (!storage.Database.IsNpgsql()) return storage.Set<Sample>().AsNoTracking().Where(InAny(ranges));
        var transponders = ranges.Select(range => range.TransponderId).ToArray();
        var facilities = ranges.Select(range => range.FacilityKey).ToArray();
        var sessions = ranges.Select(range => range.SessionId).ToArray();
        var froms = ranges.Select(range => DateTime.SpecifyKind(range.From, DateTimeKind.Utc)).ToArray();
        var tos = ranges.Select(range => DateTime.SpecifyKind(range.To, DateTimeKind.Utc)).ToArray();
        return storage.Set<Sample>().FromSql($"""
            SELECT s.* FROM statistics.sample AS s
            JOIN unnest({transponders}::uuid[], {facilities}::smallint[], {sessions}::uuid[], {froms}::timestamptz[], {tos}::timestamptz[])
                AS r(transponder_id, facility_key, session_id, time_from, time_to)
              ON s.transponder_id = r.transponder_id AND s.facility_key = r.facility_key AND s.session_id = r.session_id
             AND s.time_end > r.time_from AND s.time_end <= r.time_to
            """).AsNoTracking();
    }

    /// <summary>A sample of one of the ranges' sessions with its end inside the range: one OR term per range.</summary>
    private static System.Linq.Expressions.Expression<Func<Sample, bool>> InAny(IReadOnlyList<SampleRange> ranges)
    {
        var sample = System.Linq.Expressions.Expression.Parameter(typeof(Sample), "sample");
        System.Linq.Expressions.Expression? any = null;
        foreach (var range in ranges)
        {
            // Each range as its own captured object, so EF sends its values as parameters.
            System.Linq.Expressions.Expression<Func<Sample, bool>> term = s => s.TransponderId == range.TransponderId
                && s.FacilityKey == range.FacilityKey && s.SessionId == range.SessionId && s.TimeEnd > range.From && s.TimeEnd <= range.To;
            var body = new ParameterReplacer(term.Parameters[0], sample).Visit(term.Body);
            any = any is null ? body : System.Linq.Expressions.Expression.OrElse(any, body);
        }
        return System.Linq.Expressions.Expression.Lambda<Func<Sample, bool>>(any ?? System.Linq.Expressions.Expression.Constant(false), sample);
    }

    private sealed class ParameterReplacer(System.Linq.Expressions.ParameterExpression from, System.Linq.Expressions.ParameterExpression to)
        : System.Linq.Expressions.ExpressionVisitor
    {
        protected override System.Linq.Expressions.Expression VisitParameter(System.Linq.Expressions.ParameterExpression node) =>
            node == from ? to : base.VisitParameter(node);
    }

    internal sealed record SampleRow(DateTime TimeStart, DateTime TimeEnd, Guid CoursePointStartId,
        Guid CoursePointEndId, double Distance, double? ClosedLoopDistanceMetres);

    /// <summary>
    /// Builds the breakdown of a result from <paramref name="start"/> to <paramref name="end"/>. The drop-off point is the last of <paramref name="intermediatePoints"/>; without
    /// one there is no first or final part. A lead-in lap longer than <paramref name="maxLeadIn"/> is left out; null skips the lead-in.
    /// </summary>
    internal static StatisticsSprintBreakdownDTO Compute(DateTime start, DateTime end,
        IReadOnlyList<Guid> intermediatePoints, IEnumerable<SampleRow> samples, TimeSpan? maxLeadIn)
    {
        var ordered = samples.OrderBy(sample => sample.TimeEnd).ThenBy(sample => sample.TimeStart).ToList();
        var inside = ordered.Where(sample => sample.TimeEnd > start && sample.TimeEnd <= end).ToList();
        var before = ordered.Where(sample => sample.TimeEnd <= start).Reverse().ToList();

        var entrySample = before.FirstOrDefault(sample => sample.TimeEnd == start);
        var entry = entrySample is not null && Usable(entrySample) ? Segment(entrySample) : null;
        // The lead-in lap ends where the entry segment begins (the finish line on a flying 200 m).
        var leadIn = entrySample is not null && entry is not null && maxLeadIn is { } longest
            ? LeadIn(entrySample.TimeStart, entrySample.CoursePointStartId, before.Where(sample => sample.TimeEnd <= entrySample.TimeStart).ToList(), longest)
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
    private static StatisticsSprintSegmentDTO? LeadIn(DateTime lapEnd, Guid lapPoint, IReadOnlyList<SampleRow> before, TimeSpan maxLeadIn)
    {
        var expectedEnd = lapEnd;
        var lap = new List<SampleRow>();
        foreach (var sample in before)
        {
            if (sample.TimeEnd > expectedEnd) continue;
            if (sample.TimeEnd < expectedEnd || !Usable(sample) || lap.Count >= MaxLeadInSamples
                || lapEnd - sample.TimeStart > maxLeadIn) return null;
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

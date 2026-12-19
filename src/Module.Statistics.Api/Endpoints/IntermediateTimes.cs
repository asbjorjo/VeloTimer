using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Intermediate times of results, read from the samples (consecutive passings) inside each result: every passing of one
/// of its Simple configuration's <see cref="SimpleStatisticsItemConfig.IntermediateCoursePointIds"/> strictly between
/// the result's start and finish. Nothing is stored, so changing the points needs no recompute.
/// </summary>
internal static class IntermediateTimes
{
    /// <summary>
    /// At most this many results with intermediate points are read per call, the earliest first. The cap applies after the
    /// configuration filter, so a session full of other items cannot crowd them out.
    /// </summary>
    internal const int MaxEntries = 500;

    /// <summary>
    /// Intermediate times per entry id, for the entries whose configuration has intermediate points. Two bounded
    /// queries: the entries with such a configuration, then their samples, each read from
    /// <c>(transponder, facility, time_end, time_start)</c> within the entry's span.
    /// </summary>
    internal static async Task<Dictionary<Guid, IReadOnlyList<StatisticsIntermediateTimeDTO>>> ForEntriesAsync(
        StatisticsDbContext storage, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken)
    {
        if (entryIds.Count == 0) return [];
        var ids = entryIds.Distinct().ToArray();
        var configured = await (
                from entry in storage.Set<StatisticsEntry>().AsNoTracking()
                where ids.Contains(entry.Id)
                join config in storage.Set<SimpleStatisticsItemConfig>().AsNoTracking() on entry.StatisticsItemConfigKey equals config.Key
                where config.IntermediateCoursePointIds.Length > 0
                orderby entry.TimeEnd, entry.Id
                select new { entry.Id, entry.TimeStart, entry.TimeEnd, Points = config.IntermediateCoursePointIds })
            .Take(MaxEntries)
            .ToListAsync(cancellationToken);
        if (configured.Count == 0) return [];

        var configuredIds = configured.Select(entry => entry.Id).ToArray();
        var samples = await (
                from entry in storage.Set<StatisticsEntry>().AsNoTracking()
                where configuredIds.Contains(entry.Id)
                from sample in storage.Set<Sample>().AsNoTracking()
                where sample.TransponderId == entry.TransponderId && sample.FacilityKey == entry.FacilityKey
                    && sample.TimeEnd > entry.TimeStart && sample.TimeEnd <= entry.TimeEnd
                select new SampleRow(entry.Id, sample.TimeStart, sample.TimeEnd, sample.CoursePointEndId, sample.Distance))
            .ToListAsync(cancellationToken);
        var byEntry = samples.ToLookup(sample => sample.EntryId);
        return configured.ToDictionary(entry => entry.Id,
            entry => Compute(entry.TimeStart, entry.TimeEnd, entry.Points, byEntry[entry.Id]));
    }

    internal sealed record SampleRow(Guid EntryId, DateTime TimeStart, DateTime TimeEnd, Guid CoursePointEndId, double Distance);

    /// <summary>
    /// Walks the samples ending inside (start, end] in time order. Each passing of an intermediate point before the
    /// finish is one intermediate time. The distance adds up the samples from the start while they join end to start;
    /// after a gap or overlap it is unknown.
    /// </summary>
    internal static IReadOnlyList<StatisticsIntermediateTimeDTO> Compute(DateTime start, DateTime end,
        IReadOnlyCollection<Guid> points, IEnumerable<SampleRow> samples)
    {
        var result = new List<StatisticsIntermediateTimeDTO>();
        double? distance = 0;
        var previousEnd = start;
        foreach (var sample in samples.Where(sample => sample.TimeEnd > start && sample.TimeEnd <= end)
                     .OrderBy(sample => sample.TimeEnd).ThenBy(sample => sample.TimeStart))
        {
            distance = sample.TimeStart == previousEnd && distance is { } sum && double.IsFinite(sample.Distance) && sample.Distance > 0
                ? sum + sample.Distance : null;
            previousEnd = sample.TimeEnd;
            if (sample.TimeEnd < end && points.Contains(sample.CoursePointEndId))
                result.Add(new(sample.CoursePointEndId, distance is { } metres ? Math.Round(metres, 3) : null, sample.TimeEnd - start));
        }
        return result;
    }
}

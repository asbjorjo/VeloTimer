using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

/// <summary>A facility's course history, read through the shared configuration cache.</summary>
public interface IFacilityCourseHistoryReader
{
    ValueTask<FacilityCourseHistory> GetFacilityCourseAsync(Guid facilityId, CancellationToken cancellationToken);
}

/// <summary>Facilities could not answer, so the lap cannot be resolved now.</summary>
public sealed class FacilityLapsUnavailableException(Exception inner)
    : Exception("Facility course layouts could not be read.", inner);

/// <summary>
/// Resolves the lap item (docs/multi-sport-plan.md, phase 1). A lap belongs to the layout, not to an item name or a
/// sport: a layout's lap line is the start point of its first segment, and the lap is the Simple configuration from the
/// lap line back to itself, on the one lap item, which always takes its distance from the layout (CourseLayout), so its
/// length follows the layout (a 250 m velodrome, a 400 m oval).
///
/// <para>Lap lines are taken from every layout revision the facility has run, so all-time totals keep counting laps
/// from earlier layouts. There is one lap item: should configurations of several CourseLayout items sit on lap lines,
/// the one with the lowest key is the lap.</para>
/// </summary>
public sealed class FacilityLaps(StatisticsDbContext storage, IFacilityCourseHistoryReader courses)
{
    /// <summary>The lap lines of every layout revision the facility has run.</summary>
    public static IReadOnlySet<Guid> LapLines(FacilityCourseHistory history) =>
        history.Layouts.Where(layout => layout.Assignments.Count > 0)
            .SelectMany(layout => layout.Revisions)
            .Select(revision => revision.Segments.OrderBy(segment => segment.Order).FirstOrDefault()?.StartPointId ?? Guid.Empty)
            .Where(point => point != Guid.Empty)
            .ToHashSet();

    /// <summary>The lap item of the given facilities, or null when none has a lap configuration at its lap line.</summary>
    public async Task<StatisticsItem?> ResolveAsync(IEnumerable<Guid> facilityIds, CancellationToken cancellationToken)
    {
        var lines = new HashSet<Guid>();
        foreach (var facilityId in facilityIds.Distinct())
        {
            FacilityCourseHistory history;
            try
            {
                history = await courses.GetFacilityCourseAsync(facilityId, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw new FacilityLapsUnavailableException(exception);
            }
            lines.UnionWith(LapLines(history));
        }
        if (lines.Count == 0) return null;

        var points = lines.ToArray();
        var lapItemIds = storage.Set<SimpleStatisticsItemConfig>()
            .Where(config => config.CoursePointStart == config.CoursePointEnd && points.Contains(config.CoursePointStart))
            .Select(config => config.StatisticsItemId);
        return await storage.Set<StatisticsItem>().AsNoTracking()
            .Where(item => item.DistanceMode == StatisticsDistanceMode.CourseLayout && lapItemIds.Contains(item.Id))
            .OrderBy(item => item.Key).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>The lap item of the <paramref name="visible"/> facilities, or, when every facility is visible, of every
    /// facility Statistics has derived results at.</summary>
    public async Task<StatisticsItem?> ResolveKnownAsync(IReadOnlyCollection<Guid>? visible, CancellationToken cancellationToken) =>
        await ResolveAsync(visible ?? await storage.Set<StatisticsFacility>().AsNoTracking().Select(facility => facility.Id)
            .ToListAsync(cancellationToken), cancellationToken);
}

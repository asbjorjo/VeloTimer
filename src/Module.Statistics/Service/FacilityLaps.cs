using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

/// <summary>A facility's course history, read through the shared configuration cache.</summary>
public interface IFacilityCourseHistoryReader
{
    ValueTask<FacilityCourseHistory> GetFacilityCourseAsync(Guid facilityId, CancellationToken cancellationToken);
}

/// <summary>The lap items of a set of facilities: none, exactly one, or several (ambiguous).</summary>
public sealed record FacilityLapItems(IReadOnlyList<StatisticsItem> Items)
{
    public static FacilityLapItems None { get; } = new([]);

    /// <summary>The one lap item, or null when there is none or more than one.</summary>
    public StatisticsItem? Single => Items.Count == 1 ? Items[0] : null;
    public bool IsAmbiguous => Items.Count > 1;
}

/// <summary>Facilities could not answer, so the lap cannot be resolved now.</summary>
public sealed class FacilityLapsUnavailableException(Exception inner)
    : Exception("Facility course layouts could not be read.", inner);

/// <summary>
/// Resolves which statistics item is a facility's lap (docs/multi-sport-plan.md, phase 1). A lap belongs to the
/// layout, not to an item name or a sport: a layout's lap line is the start point of its first segment, and the lap is
/// the Simple configuration from the lap line back to itself. Its item is the facility's lap item; with a CourseLayout
/// distance the lap length follows the layout (a 250 m velodrome, a 400 m oval).
///
/// <para>Lap lines are taken from every layout revision the facility has run, so all-time totals keep counting laps
/// from earlier layouts. Lap totals and the lap Hall of Fame count one item: when the facilities asked about have
/// different lap items, the answer is ambiguous and callers report it as a definition problem, as they did for two
/// items named "Lap". A shared CourseLayout lap item serves every facility.</para>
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

    /// <summary>The lap items of the given facilities, from the lap configurations at their lap lines.</summary>
    public async Task<FacilityLapItems> ResolveAsync(IEnumerable<Guid> facilityIds, CancellationToken cancellationToken)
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
        if (lines.Count == 0) return FacilityLapItems.None;

        var points = lines.ToArray();
        var itemIds = await storage.Set<SimpleStatisticsItemConfig>().AsNoTracking()
            .Where(config => config.CoursePointStart == config.CoursePointEnd && points.Contains(config.CoursePointStart))
            .Select(config => config.StatisticsItemId).Distinct().ToListAsync(cancellationToken);
        if (itemIds.Count == 0) return FacilityLapItems.None;
        var items = await storage.Set<StatisticsItem>().AsNoTracking().Where(item => itemIds.Contains(item.Id))
            .OrderBy(item => item.Key).ToListAsync(cancellationToken);
        return new(items);
    }

    /// <summary>The lap items of the <paramref name="visible"/> facilities, or, when every facility is visible, of every
    /// facility Statistics has derived results at.</summary>
    public async Task<FacilityLapItems> ResolveKnownAsync(IReadOnlyCollection<Guid>? visible, CancellationToken cancellationToken) =>
        await ResolveAsync(visible ?? await storage.Set<StatisticsFacility>().AsNoTracking().Select(facility => facility.Id)
            .ToListAsync(cancellationToken), cancellationToken);
}

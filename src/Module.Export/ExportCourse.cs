using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Export;

/// <summary>
/// Where a facility's layouts lie on the map, for placing an exported session on them (docs/track-map-plan.md "Export
/// with positions"). Each layout has one undated outline and dated geometry revisions; a sample is placed with the
/// revision in effect when it started.
/// </summary>
public sealed class ExportCourse
{
    private readonly Dictionary<Guid, ExportCourseLayout> _layouts;

    public ExportCourse(IEnumerable<ExportCourseLayout> layouts) =>
        _layouts = layouts.Where(layout => layout.Outline is { Count: >= 2 }).GroupBy(layout => layout.LayoutId)
            .ToDictionary(group => group.Key, group => group.First());

    /// <summary>No layout has an outline.</summary>
    public static ExportCourse Empty { get; } = new([]);

    /// <summary>
    /// The map position <paramref name="distance"/> metres past course point <paramref name="pointId"/> on layout
    /// <paramref name="layoutId"/> as it was at <paramref name="at"/>; null when the layout has no outline, no revision
    /// then, or the point is not in it.
    /// </summary>
    public ExportPosition? Locate(Guid layoutId, DateTimeOffset at, Guid pointId, double distance)
    {
        if (!_layouts.TryGetValue(layoutId, out var layout)) return null;
        var revision = layout.Revisions.FirstOrDefault(revision =>
            (revision.ValidFromUtc is not { } from || from <= at) && (revision.ValidToUtc is not { } to || at < to));
        if (revision is null || revision.Segments.Count == 0) return null;
        return LayoutGeometry.Locate(layout.Outline, revision.Segments, pointId, distance) is { } position
            ? new ExportPosition(position.Latitude, position.Longitude)
            : null;
    }
}

/// <summary>A layout's outline (<c>[longitude, latitude]</c> pairs from the lap line) and its geometry revisions.</summary>
public sealed record ExportCourseLayout(Guid LayoutId, IReadOnlyList<double[]> Outline, IReadOnlyList<ExportCourseRevision> Revisions);

/// <summary>A layout revision's segments over [<see cref="ValidFromUtc"/>, <see cref="ValidToUtc"/>); null bounds are open.</summary>
public sealed record ExportCourseRevision(DateTimeOffset? ValidFromUtc, DateTimeOffset? ValidToUtc, IReadOnlyList<CourseSegmentHistoryDTO> Segments);

/// <summary>WGS84 degrees.</summary>
public readonly record struct ExportPosition(double Latitude, double Longitude);

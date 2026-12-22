using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Export;

/// <summary>
/// A facility's layouts: where they lie on the map, for placing an exported session on them (docs/track-map-plan.md
/// "Export with positions"), and where their lap line is, for splitting it into laps. Each layout has one undated outline and dated geometry revisions; a sample is placed with the
/// revision in effect when it started.
/// </summary>
public sealed class ExportCourse
{
    /// <summary>The layouts with an outline.</summary>
    private readonly Dictionary<Guid, PlacedLayout> _layouts;
    /// <summary>Every layout's lap line per revision, with or without an outline.</summary>
    private readonly Dictionary<Guid, (DateTimeOffset? From, DateTimeOffset? To, Guid LapLine)[]> _lapLines;

    public ExportCourse(IEnumerable<ExportCourseLayout> layouts)
    {
        var known = layouts.DistinctBy(layout => layout.LayoutId).ToList();
        _layouts = known.Where(layout => layout.Outline is { Count: >= 2 })
            .ToDictionary(layout => layout.LayoutId, layout => new PlacedLayout(layout, layout.Outline!));
        _lapLines = known.ToDictionary(layout => layout.LayoutId, layout => layout.Revisions.Where(revision => revision.Segments.Count > 0)
            .Select(revision => (revision.ValidFromUtc, revision.ValidToUtc, revision.Segments.MinBy(segment => segment.Order)!.StartPointId))
            .ToArray());
    }

    /// <summary>No layout is known.</summary>
    public static ExportCourse Empty { get; } = new([]);

    /// <summary>
    /// The course point at the lap line of layout <paramref name="layoutId"/> as it was at <paramref name="at"/> (where its
    /// first segment starts), or null when the layout or its revision then is not known.
    /// </summary>
    public Guid? LapLine(Guid layoutId, DateTimeOffset at)
    {
        if (!_lapLines.TryGetValue(layoutId, out var revisions)) return null;
        foreach (var (from, to, lapLine) in revisions)
            if ((from is not { } start || start <= at) && (to is not { } end || at < end)) return lapLine;
        return null;
    }

    /// <summary>
    /// The layout to place a sample from <paramref name="startPointId"/> to <paramref name="endPointId"/> on: its own
    /// layout when that has an outline, else (Statistics only names the layout of closed loops) the one layout with an
    /// outline that the facility ran at <paramref name="at"/> and whose revision then holds both points. Null when none,
    /// or several, fit.
    /// </summary>
    public Guid? Resolve(Guid? layoutId, DateTimeOffset at, Guid startPointId, Guid endPointId)
    {
        if (layoutId is { } known) return _layouts.ContainsKey(known) ? known : null;
        Guid? found = null;
        foreach (var (id, layout) in _layouts)
        {
            if (!layout.RunAt(at) || layout.RevisionAt(at) is not { } revision
                || !revision.Offsets.ContainsKey(startPointId) || !revision.Offsets.ContainsKey(endPointId)) continue;
            if (found is not null) return null;
            found = id;
        }
        return found;
    }

    /// <summary>
    /// The map position <paramref name="distance"/> metres past course point <paramref name="pointId"/> on layout
    /// <paramref name="layoutId"/> as it was at <paramref name="at"/>; null when the layout has no outline, no revision
    /// then, or the point is not in it.
    /// </summary>
    public ExportPosition? Locate(Guid layoutId, DateTimeOffset at, Guid pointId, double distance)
    {
        if (!_layouts.TryGetValue(layoutId, out var layout) || layout.RevisionAt(at) is not { } revision
            || !revision.Offsets.TryGetValue(pointId, out var start)) return null;
        var along = start + distance;
        along = revision.Closed ? Modulo(along, revision.Lap) : Math.Clamp(along, 0, revision.Lap);
        return layout.PointAt(revision.Closed, along / revision.Lap);
    }

    /// <summary>
    /// +1 when a sample from <paramref name="startPointId"/> to <paramref name="endPointId"/> rides the layout forward,
    /// -1 when it rides an open layout backwards (open courses can be ridden either way).
    /// </summary>
    public int Direction(Guid layoutId, DateTimeOffset at, Guid startPointId, Guid endPointId) =>
        _layouts.TryGetValue(layoutId, out var layout) && layout.RevisionAt(at) is { Closed: false } revision
        && revision.Offsets.TryGetValue(startPointId, out var from) && revision.Offsets.TryGetValue(endPointId, out var to)
        && to < from ? -1 : 1;

    private static double Modulo(double value, double modulus) => ((value % modulus) + modulus) % modulus;

    /// <summary>
    /// A layout with its geometry worked out once per export (a long session places tens of thousands of points):
    /// point offsets per revision and cumulative edge lengths of the outline, searched by bisection.
    /// </summary>
    private sealed class PlacedLayout
    {
        private readonly IReadOnlyList<double[]> _outline;
        private readonly double[] _cumulative; // _cumulative[i] = length up to vertex i; last entry closes the loop
        private readonly (DateTimeOffset? From, DateTimeOffset? To, PlacedRevision Revision)[] _revisions;
        private readonly IReadOnlyList<ExportCourseAssignment>? _assignments;

        public PlacedLayout(ExportCourseLayout layout, IReadOnlyList<double[]> outline)
        {
            _outline = outline;
            _assignments = layout.Assignments;
            _cumulative = new double[_outline.Count + 1];
            for (var i = 1; i <= _outline.Count; i++)
                _cumulative[i] = _cumulative[i - 1] + LayoutGeometry.Distance(_outline[i - 1], _outline[i % _outline.Count]);
            _revisions = layout.Revisions.Where(revision => revision.Segments.Count > 0 && LayoutGeometry.LapLength(revision.Segments) > 0)
                .Select(revision => (revision.ValidFromUtc, revision.ValidToUtc, new PlacedRevision(
                    LayoutGeometry.PointOffsets(revision.Segments), LayoutGeometry.LapLength(revision.Segments),
                    LayoutGeometry.IsClosed(revision.Segments))))
                .ToArray();
        }

        /// <summary>The facility ran the layout then (always, when no assignments are known).</summary>
        public bool RunAt(DateTimeOffset at) => _assignments is null || _assignments.Any(assignment =>
            (assignment.ValidFromUtc is not { } start || start <= at) && (assignment.ValidToUtc is not { } end || at < end));

        public PlacedRevision? RevisionAt(DateTimeOffset at)
        {
            foreach (var (from, to, revision) in _revisions)
                if ((from is not { } start || start <= at) && (to is not { } end || at < end)) return revision;
            return null;
        }

        /// <summary>As <see cref="LayoutGeometry.PointAt"/>, with the edge found by bisection.</summary>
        public ExportPosition PointAt(bool closed, double fraction)
        {
            var edges = closed ? _outline.Count : _outline.Count - 1;
            var total = _cumulative[edges];
            var target = Math.Clamp(fraction, 0, 1) * total;
            int low = 0, high = edges - 1;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_cumulative[middle + 1] >= target) high = middle; else low = middle + 1;
            }
            // Skip zero-length edges, as PointAt does.
            while (low < edges - 1 && _cumulative[low + 1] - _cumulative[low] <= 0) low++;
            var from = _outline[low];
            var to = _outline[(low + 1) % _outline.Count];
            var edge = _cumulative[low + 1] - _cumulative[low];
            if (edge <= 0) { var last = closed ? _outline[0] : _outline[^1]; return new ExportPosition(last[1], last[0]); }
            var t = Math.Clamp((target - _cumulative[low]) / edge, 0, 1);
            var (longitude, latitude) = LayoutGeometry.PointAt([from, to], false, t);
            return new ExportPosition(latitude, longitude);
        }
    }

    private sealed record PlacedRevision(IReadOnlyDictionary<Guid, double> Offsets, double Lap, bool Closed);
}

/// <summary>A layout's outline (<c>[longitude, latitude]</c> pairs from the lap line; null when none is drawn) and its
/// geometry revisions.</summary>
public sealed record ExportCourseLayout(Guid LayoutId, IReadOnlyList<double[]>? Outline, IReadOnlyList<ExportCourseRevision> Revisions,
    IReadOnlyList<ExportCourseAssignment>? Assignments = null);

/// <summary>When the facility ran the layout, over [<see cref="ValidFromUtc"/>, <see cref="ValidToUtc"/>); null bounds are open.</summary>
public sealed record ExportCourseAssignment(DateTimeOffset? ValidFromUtc, DateTimeOffset? ValidToUtc);

/// <summary>A layout revision's segments over [<see cref="ValidFromUtc"/>, <see cref="ValidToUtc"/>); null bounds are open.</summary>
public sealed record ExportCourseRevision(DateTimeOffset? ValidFromUtc, DateTimeOffset? ValidToUtc, IReadOnlyList<CourseSegmentHistoryDTO> Segments);

/// <summary>WGS84 degrees.</summary>
public readonly record struct ExportPosition(double Latitude, double Longitude);

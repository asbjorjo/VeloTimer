using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Facilities.Interface.Course;

/// <summary>
/// Places course points and distances on a layout's map outline (docs/track-map-plan.md "Placing points on the
/// outline"). An outline is a list of <c>[longitude, latitude]</c> pairs along the measurement line in riding direction,
/// starting at the lap line. Its drawn length is scaled to the layout's lap length, so segment lengths stay the only
/// source of distances. A closed layout joins the last vertex back to the first.
/// </summary>
public static class LayoutGeometry
{
    public const int MinimumVertices = 3;
    public const int MaximumVertices = 2000;
    /// <summary>The drawn length may differ from the lap length by at most this fraction.</summary>
    public const double MaximumLengthDeviation = 0.25;
    /// <summary>Above this fraction the editor warns that the drawn length is off.</summary>
    public const double LengthWarningDeviation = 0.05;

    private const double EarthRadiusMetres = 6_371_008.8;
    private const double MinimumEdgeMetres = 0.01;

    /// <summary>Null when the outline is well formed; otherwise why not.</summary>
    public static string? Validate(IReadOnlyList<double[]>? outline)
    {
        if (outline is null) return "The outline is required.";
        if (outline.Count is < MinimumVertices or > MaximumVertices)
            return $"An outline has {MinimumVertices} to {MaximumVertices} points.";
        for (var i = 0; i < outline.Count; i++)
        {
            var point = outline[i];
            if (point is null || point.Length != 2) return "Each outline point is a [longitude, latitude] pair.";
            if (!double.IsFinite(point[0]) || point[0] is < -180 or > 180) return "Longitudes are between -180 and 180.";
            if (!double.IsFinite(point[1]) || point[1] is < -90 or > 90) return "Latitudes are between -90 and 90.";
            if (i > 0 && Distance(outline[i - 1], point) < MinimumEdgeMetres) return "Consecutive outline points must differ.";
        }
        return null;
    }

    /// <summary>
    /// Null when the drawn length fits the lap length (within <see cref="MaximumLengthDeviation"/>); otherwise why not.
    /// </summary>
    public static string? ValidateLength(IReadOnlyList<double[]> outline, bool closed, double lapLength)
    {
        if (lapLength <= 0) return null;
        var drawn = Length(outline, closed);
        return Math.Abs(drawn - lapLength) > lapLength * MaximumLengthDeviation
            ? $"The outline is {drawn:0} m long, but the layout is {lapLength:0} m; draw it within {MaximumLengthDeviation:P0}."
            : null;
    }

    /// <summary>Whether the layout is a loop: its last segment ends where the first starts.</summary>
    public static bool IsClosed(IReadOnlyList<CourseSegmentHistoryDTO> segments)
    {
        var ordered = segments.OrderBy(segment => segment.Order).ToList();
        return ordered.Count > 0 && ordered[^1].EndPointId == ordered[0].StartPointId;
    }

    /// <summary>The layout's lap length: the sum of its segment lengths, in metres.</summary>
    public static double LapLength(IReadOnlyList<CourseSegmentHistoryDTO> segments) =>
        segments.Where(segment => segment.Length > 0).Sum(segment => segment.Length);

    /// <summary>The outline's drawn length in metres (great-circle), including the closing edge of a closed layout.</summary>
    public static double Length(IReadOnlyList<double[]> outline, bool closed)
    {
        var length = 0.0;
        for (var i = 1; i < outline.Count; i++) length += Distance(outline[i - 1], outline[i]);
        if (closed && outline.Count > 1) length += Distance(outline[^1], outline[0]);
        return length;
    }

    /// <summary>
    /// Each course point's distance from the lap line along the layout, in metres. A point that appears more than once
    /// keeps its first appearance.
    /// </summary>
    public static IReadOnlyDictionary<Guid, double> PointOffsets(IReadOnlyList<CourseSegmentHistoryDTO> segments)
    {
        var offsets = new Dictionary<Guid, double>();
        var distance = 0.0;
        foreach (var segment in segments.OrderBy(segment => segment.Order))
        {
            offsets.TryAdd(segment.StartPointId, distance);
            distance += Math.Max(segment.Length, 0);
            offsets.TryAdd(segment.EndPointId, distance);
        }
        return offsets;
    }

    /// <summary>
    /// The map position <paramref name="distance"/> metres along the layout from <paramref name="pointId"/>, or null
    /// when the point is not in the layout. A closed layout wraps around; an open one stops at its ends.
    /// </summary>
    public static (double Longitude, double Latitude)? Locate(IReadOnlyList<double[]> outline,
        IReadOnlyList<CourseSegmentHistoryDTO> segments, Guid pointId, double distance)
    {
        if (!PointOffsets(segments).TryGetValue(pointId, out var start)) return null;
        var lap = LapLength(segments);
        if (lap <= 0) return null;
        var closed = IsClosed(segments);
        var along = start + distance;
        along = closed ? Modulo(along, lap) : Math.Clamp(along, 0, lap);
        return PointAt(outline, closed, along / lap);
    }

    /// <summary>
    /// The point at <paramref name="fraction"/> (0 to 1) of the outline's drawn length, interpolated linearly between
    /// vertices. A closed outline wraps fractions outside 0..1; an open one clamps them.
    /// </summary>
    public static (double Longitude, double Latitude) PointAt(IReadOnlyList<double[]> outline, bool closed, double fraction)
    {
        if (outline.Count == 0) throw new ArgumentException("The outline has no points.", nameof(outline));
        fraction = closed ? Modulo(fraction, 1) : Math.Clamp(fraction, 0, 1);
        var target = fraction * Length(outline, closed);
        var edges = closed ? outline.Count : outline.Count - 1;
        var travelled = 0.0;
        for (var i = 0; i < edges; i++)
        {
            var from = outline[i];
            var to = outline[(i + 1) % outline.Count];
            var edge = Distance(from, to);
            if (travelled + edge >= target && edge > 0)
            {
                var t = (target - travelled) / edge;
                return (NormalizeLongitude(from[0] + LongitudeDelta(from[0], to[0]) * t), from[1] + (to[1] - from[1]) * t);
            }
            travelled += edge;
        }
        var last = closed ? outline[0] : outline[^1];
        return (last[0], last[1]);
    }

    /// <summary>
    /// The mean of the outline's vertices, for a facility pin. Longitudes are unwrapped around the first vertex, so an
    /// outline across ±180° gets its centre there and not near 0°.
    /// </summary>
    public static (double Longitude, double Latitude) Centre(IReadOnlyList<double[]> outline)
    {
        var origin = outline[0][0];
        return (NormalizeLongitude(origin + outline.Average(point => LongitudeDelta(origin, point[0]))),
            outline.Average(point => point[1]));
    }

    /// <summary>The shortest signed longitude step from <paramref name="from"/> to <paramref name="to"/>, in [-180, 180).</summary>
    private static double LongitudeDelta(double from, double to) => Modulo(to - from + 180, 360) - 180;

    /// <summary>A longitude in [-180, 180]; keeps an exact 180 as given.</summary>
    private static double NormalizeLongitude(double longitude) =>
        longitude is >= -180 and <= 180 ? longitude : Modulo(longitude + 180, 360) - 180;

    /// <summary>Great-circle distance in metres between two <c>[longitude, latitude]</c> points (haversine).</summary>
    public static double Distance(double[] from, double[] to)
    {
        var lat1 = Radians(from[1]);
        var lat2 = Radians(to[1]);
        var dLat = lat2 - lat1;
        var dLon = Radians(to[0] - from[0]);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusMetres * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    private static double Radians(double degrees) => degrees * Math.PI / 180;

    private static double Modulo(double value, double modulus) => (value % modulus + modulus) % modulus;
}

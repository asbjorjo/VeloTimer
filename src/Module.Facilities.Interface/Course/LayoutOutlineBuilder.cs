namespace VeloTime.Module.Facilities.Interface.Course;

/// <summary>
/// Builds and edits layout outlines for the admin map editor (docs/track-map-plan.md "Editing on a map"): the oval
/// generator, moving the lap line, trimming an imported track to one lap and slicing an outline per segment. Points are
/// <c>[longitude, latitude]</c> pairs. Distances are metres on a local flat projection around the track, which at track
/// scale matches the great-circle lengths of <see cref="LayoutGeometry"/> to millimetres.
/// </summary>
public static class LayoutOutlineBuilder
{
    /// <summary>Vertices on each half-circle bend of a generated oval.</summary>
    public const int VerticesPerBend = 32;
    /// <summary>Imported points closer than this to the previous kept point are dropped.</summary>
    public const double MinimumImportSpacingMetres = 0.5;

    private const double EarthRadiusMetres = 6_371_008.8;
    private const double MetresPerDegree = EarthRadiusMetres * Math.PI / 180;
    private const double SameDistance = 1e-6;
    private const double MinimumEdgeMetres = 0.01;

    /// <summary>
    /// A stadium-shaped oval (two straights joined by half-circle bends) of <paramref name="lapLength"/> metres, ridden
    /// anticlockwise. The straights run along <paramref name="headingDegrees"/> (compass bearing); the home straight is
    /// on the right-hand side of that heading. The outline starts at the lap line, <paramref name="lapLineOffsetMetres"/>
    /// along the riding direction from the middle of the home straight. When the bends alone are longer than the lap,
    /// the straights are empty and the oval is a circle of the given radius.
    /// </summary>
    public static IReadOnlyList<double[]> Oval(double centreLongitude, double centreLatitude, double headingDegrees,
        double bendRadiusMetres, double lapLength, double lapLineOffsetMetres)
    {
        if (!(bendRadiusMetres > 0) || !double.IsFinite(bendRadiusMetres))
            throw new ArgumentOutOfRangeException(nameof(bendRadiusMetres), "The bend radius must be positive.");
        var shape = new OvalShape(bendRadiusMetres, Math.Max(0, (lapLength - 2 * Math.PI * bendRadiusMetres) / 2));
        var total = shape.Length;
        var start = Modulo(lapLineOffsetMetres, total);
        var stops = shape.Breakpoints().Append(start)
            .Select(t => Modulo(t - start, total))
            .Order()
            .ToList();
        var outline = new List<double[]>();
        var previous = double.NegativeInfinity;
        foreach (var along in stops)
        {
            if (along - previous < MinimumEdgeMetres || total - along < MinimumEdgeMetres && along > 0)
                continue;
            var (a, s) = shape.At(Modulo(start + along, total));
            outline.Add(FromLocal(centreLongitude, centreLatitude, Rotate(a, s, headingDegrees)));
            previous = along;
        }
        return outline;
    }

    /// <summary>The oval's turning handle: the apex of the bend ahead of the home straight.</summary>
    public static (double Longitude, double Latitude) OvalHandle(double centreLongitude, double centreLatitude,
        double headingDegrees, double bendRadiusMetres, double lapLength)
    {
        var straight = Math.Max(0, (lapLength - 2 * Math.PI * bendRadiusMetres) / 2);
        var point = FromLocal(centreLongitude, centreLatitude, Rotate(straight / 2 + bendRadiusMetres, 0, headingDegrees));
        return (point[0], point[1]);
    }

    /// <summary>The compass bearing in degrees (0 to 360) from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static double Bearing(double[] from, double[] to)
    {
        var (east, north) = ToLocal(from[0], from[1], to);
        return Modulo(Math.Atan2(east, north) * 180 / Math.PI, 360);
    }

    /// <summary>
    /// How far along the outline (in drawn metres from its first vertex) the point nearest <paramref name="point"/> lies.
    /// </summary>
    public static double Project(IReadOnlyList<double[]> outline, bool closed, double[] point)
    {
        if (outline.Count == 0) throw new ArgumentException("The outline has no points.", nameof(outline));
        var origin = outline[0];
        var (px, py) = ToLocal(origin[0], origin[1], point);
        var best = double.PositiveInfinity;
        var bestAlong = 0.0;
        var travelled = 0.0;
        foreach (var (from, to) in Edges(outline, closed))
        {
            var (ax, ay) = ToLocal(origin[0], origin[1], from);
            var (bx, by) = ToLocal(origin[0], origin[1], to);
            var (dx, dy) = (bx - ax, by - ay);
            var length = Math.Sqrt(dx * dx + dy * dy);
            var t = length > 0 ? Math.Clamp(((px - ax) * dx + (py - ay) * dy) / (length * length), 0, 1) : 0;
            var (cx, cy) = (ax + dx * t, ay + dy * t);
            var gap = (px - cx) * (px - cx) + (py - cy) * (py - cy);
            if (gap < best) { best = gap; bestAlong = travelled + length * t; }
            travelled += length;
        }
        if (outline.Count == 1) return 0;
        return bestAlong;
    }

    /// <summary>
    /// The outline starting <paramref name="distance"/> drawn metres along it: a closed outline is turned so the new
    /// start leads (the lap line moves, the loop stays); an open one loses everything before it.
    /// </summary>
    public static IReadOnlyList<double[]> StartAt(IReadOnlyList<double[]> outline, bool closed, double distance)
    {
        if (outline.Count < 2) return outline.ToList();
        var total = PlanarLength(outline, closed);
        distance = closed ? Modulo(distance, total) : Math.Clamp(distance, 0, total);
        var path = closed ? outline.Append(outline[0]).ToList() : outline.ToList();
        var (index, start) = Split(path, distance);
        var result = new List<double[]> { start };
        if (closed)
        {
            // Walk once round from the split point back to it, without repeating the start.
            for (var i = 1; i < path.Count; i++)
                AddDistinct(result, path[(index + i) % (path.Count - 1)]);
            if (result.Count > 1 && Gap(result[^1], result[0]) < MinimumEdgeMetres) result.RemoveAt(result.Count - 1);
        }
        else
        {
            for (var i = index + 1; i < path.Count; i++) AddDistinct(result, path[i]);
        }
        return result;
    }

    /// <summary>
    /// One lap of a recording, starting where it passes closest to <paramref name="point"/> (the picked lap line). A
    /// recording of a single loop of a closed layout (under one and a half laps) is turned round to start there; a longer
    /// one is cut from there onwards. The result is an open line of at most <paramref name="lapLength"/> metres.
    /// </summary>
    public static IReadOnlyList<double[]> LapFrom(IReadOnlyList<double[]> recording, double[] point, double lapLength, bool closed)
    {
        if (recording.Count < 2) return recording.ToList();
        var length = PlanarLength(recording, false);
        IReadOnlyList<double[]> rest;
        if (closed && lapLength > 0 && length < 1.5 * lapLength)
        {
            var loop = StartAt(recording, true, Project(recording, true, point));
            rest = loop.Append(loop[0]).ToList();
        }
        else rest = StartAt(recording, false, Project(recording, false, point));
        return lapLength > 0 ? TrimToLength(rest, lapLength) : rest;
    }

    /// <summary>The first <paramref name="length"/> drawn metres of an open outline, ending on an interpolated point.</summary>
    public static IReadOnlyList<double[]> TrimToLength(IReadOnlyList<double[]> outline, double length)
    {
        if (outline.Count < 2 || length <= 0) return outline.ToList();
        if (PlanarLength(outline, false) <= length) return outline.ToList();
        var (index, end) = Split(outline, length);
        var result = outline.Take(index + 1).ToList();
        AddDistinct(result, end);
        return result;
    }

    /// <summary>
    /// An imported track made fit for an outline: points closer than <see cref="MinimumImportSpacingMetres"/> to the
    /// previous one are dropped, a closing point that repeats the first is dropped for a closed layout, and at most
    /// <paramref name="maximumVertices"/> evenly picked points are kept (the first and last always).
    /// </summary>
    public static IReadOnlyList<double[]> Simplify(IReadOnlyList<double[]> outline, bool closed,
        int maximumVertices = LayoutGeometry.MaximumVertices)
    {
        var kept = new List<double[]>();
        foreach (var point in outline)
            if (kept.Count == 0 || Gap(kept[^1], point) >= MinimumImportSpacingMetres) kept.Add(point);
        if (closed) while (kept.Count > 1 && Gap(kept[^1], kept[0]) < MinimumImportSpacingMetres) kept.RemoveAt(kept.Count - 1);
        if (kept.Count <= maximumVertices) return kept;
        var step = (kept.Count - 1) / (double)(maximumVertices - 1);
        return Enumerable.Range(0, maximumVertices).Select(i => kept[(int)Math.Round(i * step)]).ToList();
    }

    /// <summary>
    /// The part of the outline from <paramref name="from"/> to <paramref name="to"/> drawn metres along it. On a closed
    /// outline a slice may run past the lap line.
    /// </summary>
    public static IReadOnlyList<double[]> Slice(IReadOnlyList<double[]> outline, bool closed, double from, double to)
    {
        if (outline.Count < 2) return outline.ToList();
        var total = PlanarLength(outline, closed);
        var path = closed ? outline.Append(outline[0]).ToList() : outline.ToList();
        if (closed && to - from >= total - SameDistance) return path;
        if (!closed) { from = Math.Clamp(from, 0, total); to = Math.Clamp(to, 0, total); }
        else { from = Modulo(from, total); to = from + Modulo(to - from, total); }
        if (to <= from) return [];
        if (closed)
        {
            var turned = StartAt(outline, true, from).ToList();
            turned.Add(turned[0]);
            return TrimToLength(turned, to - from);
        }
        var (index, start) = Split(path, from);
        var rest = new List<double[]> { start };
        for (var i = index + 1; i < path.Count; i++) AddDistinct(rest, path[i]);
        return TrimToLength(rest, to - from);
    }

    /// <summary>The drawn length in metres on the local projection (matches <see cref="LayoutGeometry.Length"/>).</summary>
    public static double PlanarLength(IReadOnlyList<double[]> outline, bool closed) =>
        Edges(outline, closed).Sum(edge => Gap(edge.From, edge.To));

    private static IEnumerable<(double[] From, double[] To)> Edges(IReadOnlyList<double[]> outline, bool closed)
    {
        for (var i = 1; i < outline.Count; i++) yield return (outline[i - 1], outline[i]);
        if (closed && outline.Count > 1) yield return (outline[^1], outline[0]);
    }

    /// <summary>The index of the vertex before <paramref name="distance"/> and the interpolated point there.</summary>
    private static (int Index, double[] Point) Split(IReadOnlyList<double[]> path, double distance)
    {
        var travelled = 0.0;
        for (var i = 1; i < path.Count; i++)
        {
            var edge = Gap(path[i - 1], path[i]);
            if (travelled + edge >= distance && edge > 0)
            {
                var t = (distance - travelled) / edge;
                if (t >= 1 - 1e-9) return (i, path[i]);
                var (east, north) = ToLocal(path[i - 1][0], path[i - 1][1], path[i]);
                return (i - 1, FromLocal(path[i - 1][0], path[i - 1][1], (east * t, north * t)));
            }
            travelled += edge;
        }
        return (path.Count - 1, path[^1]);
    }

    private static void AddDistinct(List<double[]> points, double[] point)
    {
        if (points.Count == 0 || Gap(points[^1], point) >= MinimumEdgeMetres) points.Add(point);
    }

    private static double Gap(double[] from, double[] to)
    {
        var (east, north) = ToLocal(from[0], from[1], to);
        return Math.Sqrt(east * east + north * north);
    }

    private static (double East, double North) ToLocal(double originLongitude, double originLatitude, double[] point)
    {
        var dLon = Modulo(point[0] - originLongitude + 180, 360) - 180;
        var latitude = (originLatitude + point[1]) / 2 * Math.PI / 180;
        return (dLon * MetresPerDegree * Math.Cos(latitude), (point[1] - originLatitude) * MetresPerDegree);
    }

    private static double[] FromLocal(double originLongitude, double originLatitude, (double East, double North) offset)
    {
        var latitude = originLatitude + offset.North / MetresPerDegree;
        var mid = (originLatitude + latitude) / 2 * Math.PI / 180;
        var longitude = originLongitude + offset.East / (MetresPerDegree * Math.Cos(mid));
        if (longitude is < -180 or > 180) longitude = Modulo(longitude + 180, 360) - 180;
        return [longitude, latitude];
    }

    /// <summary>Local (along heading, right of heading) metres to (east, north).</summary>
    private static (double East, double North) Rotate(double along, double right, double headingDegrees)
    {
        var h = headingDegrees * Math.PI / 180;
        return (along * Math.Sin(h) + right * Math.Cos(h), along * Math.Cos(h) - right * Math.Sin(h));
    }

    private static double Modulo(double value, double modulus) => (value % modulus + modulus) % modulus;

    /// <summary>A stadium in local metres: along the straights and to their right, ridden anticlockwise.</summary>
    private readonly record struct OvalShape(double Radius, double Straight)
    {
        public double Length => 2 * Straight + 2 * Math.PI * Radius;
        private double Bend => Math.PI * Radius;

        /// <summary>Straight ends and bend samples, measured from the middle of the home straight.</summary>
        public IEnumerable<double> Breakpoints()
        {
            yield return 0;
            var firstBend = Straight / 2;
            var secondBend = Straight * 1.5 + Bend;
            for (var i = 0; i <= VerticesPerBend; i++)
            {
                yield return firstBend + Bend * i / VerticesPerBend;
                yield return secondBend + Bend * i / VerticesPerBend;
            }
        }

        public (double Along, double Right) At(double t)
        {
            var half = Straight / 2;
            if (t < half) return (t, Radius);
            t -= half;
            if (t < Bend) { var angle = t / Radius; return (half + Radius * Math.Sin(angle), Radius * Math.Cos(angle)); }
            t -= Bend;
            if (t < Straight) return (half - t, -Radius);
            t -= Straight;
            if (t < Bend) { var angle = t / Radius; return (-half - Radius * Math.Sin(angle), -Radius * Math.Cos(angle)); }
            t -= Bend;
            return (-half + t, Radius);
        }
    }
}

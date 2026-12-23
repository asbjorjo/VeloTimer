using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.WebUI.Mud.Client.Components.Ui;

namespace VeloTime.WebUI.Mud.Client.Maps;

/// <summary>What <see cref="TrackMap"/> draws over the basemap. Points are <c>[longitude, latitude]</c>.</summary>
public sealed record TrackMapOverlay
{
    public static TrackMapOverlay Empty { get; } = new();

    /// <summary>Outline pieces, one per layout segment, in the segment's colour.</summary>
    public IReadOnlyList<TrackMapLine> Lines { get; init; } = [];
    public IReadOnlyList<TrackMapPoint> Points { get; init; } = [];
    /// <summary>The lap line, drawn as a bar across the outline's first vertex.</summary>
    public double[]? LapLine { get; init; }
    /// <summary>Riding direction at the lap line (compass degrees); the bar is drawn across it.</summary>
    public double LapLineBearing { get; init; }
    public IReadOnlyList<TrackMapArrow> Arrows { get; init; } = [];
    /// <summary>Draggable outline vertices (drawing and imported outlines).</summary>
    public IReadOnlyList<double[]> Vertices { get; init; } = [];
    /// <summary>Draggable editor handles, such as the oval's centre and turning handle.</summary>
    public IReadOnlyList<TrackMapHandle> Handles { get; init; } = [];
    public double[]? Pin { get; init; }
    public bool PinDraggable { get; init; }
    /// <summary>Labelled pins that can be clicked, such as the facilities on the public map.</summary>
    public IReadOnlyList<TrackMapPlace> Places { get; init; } = [];
}

public sealed record TrackMapLine(IReadOnlyList<double[]> Coordinates, string Color);
public sealed record TrackMapPoint(double Longitude, double Latitude, string Label, bool Timed);
/// <summary>A riding-direction arrow at a point, pointing along <see cref="Bearing"/> (compass degrees).</summary>
public sealed record TrackMapArrow(double Longitude, double Latitude, double Bearing);
public sealed record TrackMapHandle(string Id, double Longitude, double Latitude, string Label);
/// <summary>A labelled pin; a click on it comes back as <see cref="TrackMap.OnPlaceClicked"/> with its <see cref="Id"/>.</summary>
public sealed record TrackMapPlace(string Id, double Longitude, double Latitude, string Label);

/// <summary>A facility whose live riders <see cref="TrackMap"/> shows, with the tracks they can be on.</summary>
public sealed record TrackMapLive(Guid Id, IReadOnlyList<TrackMapLiveTrack> Tracks);
/// <summary>A track to place riders on. <see cref="Lap"/> is its length in metres.</summary>
public sealed record TrackMapLiveTrack(Guid Id, bool Closed, double Lap, IReadOnlyList<double[]> Outline, IReadOnlyList<TrackMapLivePoint> Points);
/// <summary>A course point <see cref="At"/> metres from the lap line.</summary>
public sealed record TrackMapLivePoint(Guid Id, double At, bool Timed);

/// <summary>
/// A layout segment as the map needs it. Course points are told apart by <see cref="StartId"/>/<see cref="EndId"/> (names
/// may repeat); without ids, by label.
/// </summary>
public sealed record TrackMapSegment(string StartLabel, string EndLabel, double Length, bool StartTimed, bool EndTimed,
    Guid? StartId = null, Guid? EndId = null);

public static class TrackMapOverlays
{
    /// <summary>
    /// The outline cut into one line per segment (scaled from segment lengths to the drawn length), course points at
    /// segment ends, the lap line and a direction arrow in the middle of each segment.
    /// </summary>
    public static TrackMapOverlay ForLayout(IReadOnlyList<double[]> outline, IReadOnlyList<TrackMapSegment> segments, bool closed)
    {
        if (outline.Count < 2) return TrackMapOverlay.Empty;
        var drawn = LayoutOutlineBuilder.PlanarLength(outline, closed);
        var lap = segments.Sum(segment => Math.Max(segment.Length, 0));
        var lapBearing = LapBearing(outline, closed);
        if (segments.Count == 0 || lap <= 0)
            return new() { Lines = [new(Closed(outline, closed), ChartColors.Palette[0])], LapLine = outline[0], LapLineBearing = lapBearing };
        var scale = drawn / lap;
        var lines = new List<TrackMapLine>();
        var points = new List<TrackMapPoint>();
        var arrows = new List<TrackMapArrow>();
        var labelled = new HashSet<string>();
        var along = 0.0;
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var length = Math.Max(segment.Length, 0) * scale;
            var piece = LayoutOutlineBuilder.Slice(outline, closed, along, along + length);
            if (piece.Count >= 2)
            {
                lines.Add(new(piece, ChartColors.Palette[i % ChartColors.Palette.Length]));
                var (start, end) = Around(outline, closed, along + length / 2);
                var middle = LayoutGeometry.PointAt(outline, closed, drawn > 0 ? (along + length / 2) / drawn : 0);
                arrows.Add(new(middle.Longitude, middle.Latitude, LayoutOutlineBuilder.Bearing(start, end)));
            }
            AddPoint(points, labelled, outline, closed, drawn, along, segment.StartId?.ToString() ?? segment.StartLabel, segment.StartLabel, segment.StartTimed);
            along += length;
            AddPoint(points, labelled, outline, closed, drawn, along, segment.EndId?.ToString() ?? segment.EndLabel, segment.EndLabel, segment.EndTimed);
        }
        return new() { Lines = lines, Points = points, Arrows = arrows, LapLine = outline[0], LapLineBearing = lapBearing };
    }

    private static void AddPoint(List<TrackMapPoint> points, HashSet<string> labelled, IReadOnlyList<double[]> outline,
        bool closed, double drawn, double along, string key, string label, bool timed)
    {
        if (!labelled.Add(key)) return;
        var position = LayoutGeometry.PointAt(outline, closed, drawn > 0 ? along / drawn : 0);
        points.Add(new(position.Longitude, position.Latitude, label, timed));
    }

    /// <summary>The riding direction where the outline starts: across the closing edge for a loop.</summary>
    private static double LapBearing(IReadOnlyList<double[]> outline, bool closed)
    {
        if (!closed) return LayoutOutlineBuilder.Bearing(outline[0], outline[1]);
        var (before, after) = Around(outline, closed, 0);
        return LayoutOutlineBuilder.Bearing(before, after);
    }

    /// <summary>Two points a metre either side of <paramref name="along"/>, for the riding direction there.</summary>
    private static (double[] Before, double[] After) Around(IReadOnlyList<double[]> outline, bool closed, double along)
    {
        var drawn = LayoutOutlineBuilder.PlanarLength(outline, closed);
        var before = LayoutGeometry.PointAt(outline, closed, (along - 1) / drawn);
        var after = LayoutGeometry.PointAt(outline, closed, (along + 1) / drawn);
        return ([before.Longitude, before.Latitude], [after.Longitude, after.Latitude]);
    }

    private static IReadOnlyList<double[]> Closed(IReadOnlyList<double[]> outline, bool closed) =>
        closed ? outline.Append(outline[0]).ToList() : outline;
}

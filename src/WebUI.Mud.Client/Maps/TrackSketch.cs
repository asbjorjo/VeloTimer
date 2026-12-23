using System.Globalization;
using System.Text;
using System.Text.Json;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Maps;

/// <summary>
/// A flat drawing of course layouts for info screens (docs/track-map-plan.md, "Live track map on an info screen"): the
/// outlines in metres, turned so the track lies along the screen, and scaled into an SVG view box. Drawn without a
/// basemap, so it needs no WebGL and no outside map service. <c>display-track.js</c> reads <see cref="Data"/> to place riders.
/// </summary>
public sealed class TrackSketch
{
    public const double Width = 1000;
    private const double MaximumHeight = 760, MinimumHeight = 320;
    /// <summary>Room around the track for the riders' names.</summary>
    private const double MarginX = 150, MarginY = 80;
    private const double LabelSize = 18;

    /// <summary>One outline as an SVG path.</summary>
    public sealed record Line(string Path);
    /// <summary>A bar across the track at a timed point; <see cref="Lap"/> marks the lap line.</summary>
    public sealed record Bar(double X1, double Y1, double X2, double Y2, bool Lap);
    public sealed record Label(double X, double Y, string Text);

    public double Height { get; private init; }
    public IReadOnlyList<Line> Lines { get; private init; } = [];
    public IReadOnlyList<Bar> Bars { get; private init; } = [];
    public IReadOnlyList<Label> Labels { get; private init; } = [];
    /// <summary>What the screen's script needs, as JSON: <c>w</c>, <c>h</c>, the <c>labels</c> to keep names off, and per
    /// track <c>id</c>, <c>closed</c>, <c>lap</c> (metres), <c>xy</c> (drawing coordinates), <c>centre</c> and the course
    /// <c>points</c> (<c>id</c>, <c>at</c> metres from the lap line, <c>timed</c>).</summary>
    public string Data { get; private init; } = "{}";

    /// <summary>Tracks need an outline of at least two points and a lap length above zero, as the Displays API sends them.</summary>
    public static TrackSketch For(IReadOnlyList<DisplayTrackDTO> tracks)
    {
        var plane = Plane(tracks.Select(track => track.Outline).ToArray());
        var turn = Turn(plane);
        var turned = plane.Select(line => line.Select(point => Rotate(point, turn)).ToArray()).ToArray();
        var all = turned.SelectMany(line => line).ToArray();
        double left = all.Min(p => p.X), top = all.Min(p => p.Y);
        double spanX = all.Max(p => p.X) - left, spanY = all.Max(p => p.Y) - top;
        var scale = Math.Min((Width - 2 * MarginX) / Math.Max(spanX, 1e-6), (MaximumHeight - 2 * MarginY) / Math.Max(spanY, 1e-6));
        var height = Math.Max(spanY * scale + 2 * MarginY, MinimumHeight);
        double shiftX = (Width - spanX * scale) / 2, shiftY = (height - spanY * scale) / 2;
        var drawn = turned.Select(line => line.Select(p => (X: Round((p.X - left) * scale + shiftX), Y: Round((p.Y - top) * scale + shiftY))).ToArray()).ToArray();

        var bars = new List<Bar>();
        var labels = new List<Label>();
        foreach (var (track, line) in tracks.Zip(drawn))
        {
            var centre = Centre(line);
            foreach (var point in track.Points.Where(point => point.Timed || point.OffsetMetres == 0))
            {
                var lap = point.OffsetMetres == 0;
                var (x, y, nx, ny) = At(line, track.Closed, point.OffsetMetres / track.LapLengthMetres, centre);
                var half = lap ? 24 : 16;
                bars.Add(new(Round(x - nx * half), Round(y - ny * half), Round(x + nx * half), Round(y + ny * half), lap));
                if (point.Name.Length == 0) continue;
                // On the inside, where riders' names go only when the outside is taken.
                var (w, h) = Size(point.Name);
                labels.Add(new(Round(x - nx * (w / 2 + 34)), Round(y - ny * (h / 2 + 30)), point.Name));
            }
        }
        var data = new
        {
            w = Width, h = Round(height),
            labels = labels.Select(label => Size(label.Text) is var (w, h) ? new[] { Round(label.X - w / 2), Round(label.Y - h / 2), Round(w), h } : []).ToArray(),
            tracks = tracks.Zip(drawn).Select(pair => new
            {
                id = pair.First.LayoutId, closed = pair.First.Closed, lap = pair.First.LapLengthMetres,
                xy = pair.Second.SelectMany(p => new[] { p.X, p.Y }).ToArray(),
                centre = Centre(pair.Second) is var (x, y) ? new[] { Round(x), Round(y) } : [],
                points = pair.First.Points.Select(point => new { id = point.Id, at = point.OffsetMetres, timed = point.Timed }).ToArray()
            }).ToArray()
        };
        return new()
        {
            Height = Round(height), Bars = bars, Labels = labels, Data = JsonSerializer.Serialize(data),
            Lines = tracks.Zip(drawn).Select(pair => new Line(Path(pair.Second, pair.First.Closed))).ToArray()
        };
    }

    public static string Number(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>The outlines in metres east (x) and south (y) of the first point; near enough flat over a track.</summary>
    private static (double X, double Y)[][] Plane(IReadOnlyList<double[]>[] outlines)
    {
        const double metresPerDegree = 111_195;
        var origin = outlines[0][0];
        var narrowing = Math.Cos(origin[1] * Math.PI / 180);
        return outlines.Select(outline => outline.Select(point =>
        {
            // The shorter way round, for a track across ±180°.
            var east = ((point[0] - origin[0] + 540) % 360 + 360) % 360 - 180;
            return (east * narrowing * metresPerDegree, (origin[1] - point[1]) * metresPerDegree);
        }).ToArray()).ToArray();
    }

    /// <summary>The turn (radians, at most a quarter either way from north up) that fits the tracks in the smallest box, long side across.</summary>
    private static double Turn((double X, double Y)[][] lines)
    {
        var all = lines.SelectMany(line => line).ToArray();
        // 180 trial turns need no more than a few hundred points.
        var step = Math.Max(1, all.Length / 300);
        var points = all.Where((_, i) => i % step == 0).ToArray();
        var (best, area) = (0.0, double.PositiveInfinity);
        for (var degrees = -89; degrees <= 90; degrees++)
        {
            var turned = points.Select(point => Rotate(point, degrees * Math.PI / 180)).ToArray();
            double width = turned.Max(p => p.X) - turned.Min(p => p.X), height = turned.Max(p => p.Y) - turned.Min(p => p.Y);
            // A little slack, so equal boxes keep the turn found first.
            if (width < height || width * height >= area * 0.999) continue;
            (best, area) = (degrees * Math.PI / 180, width * height);
        }
        return best;
    }

    private static (double X, double Y) Rotate((double X, double Y) point, double angle) =>
        (point.X * Math.Cos(angle) - point.Y * Math.Sin(angle), point.X * Math.Sin(angle) + point.Y * Math.Cos(angle));

    private static (double X, double Y) Centre((double X, double Y)[] line) =>
        ((line.Min(p => p.X) + line.Max(p => p.X)) / 2, (line.Min(p => p.Y) + line.Max(p => p.Y)) / 2);

    /// <summary>The place at a fraction of the drawn length, and the unit vector pointing out of the track there.</summary>
    private static (double X, double Y, double Nx, double Ny) At((double X, double Y)[] line, bool closed, double fraction, (double X, double Y) centre)
    {
        var edges = closed ? line.Length : line.Length - 1;
        double Edge(int i) => Math.Sqrt(Math.Pow(line[(i + 1) % line.Length].X - line[i].X, 2) + Math.Pow(line[(i + 1) % line.Length].Y - line[i].Y, 2));
        var target = Math.Clamp(fraction, 0, 1) * Enumerable.Range(0, edges).Sum(Edge);
        for (var i = 0; ; i++)
        {
            var length = Edge(i);
            if (target > length && i < edges - 1) { target -= length; continue; }
            var (from, to) = (line[i], line[(i + 1) % line.Length]);
            var t = length > 0 ? Math.Min(target / length, 1) : 0;
            double x = from.X + (to.X - from.X) * t, y = from.Y + (to.Y - from.Y) * t;
            var (nx, ny) = length > 0 ? ((to.Y - from.Y) / length, (from.X - to.X) / length) : (0, -1);
            return (x - centre.X) * nx + (y - centre.Y) * ny < 0 ? (x, y, -nx, -ny) : (x, y, nx, ny);
        }
    }

    /// <summary>About how much room a label takes; close enough to keep names off it.</summary>
    private static (double Width, double Height) Size(string text) => (text.Length * LabelSize * 0.52 + 4, LabelSize * 1.2);

    private static string Path((double X, double Y)[] line, bool closed)
    {
        var path = new StringBuilder();
        foreach (var (x, y) in line) path.Append(path.Length == 0 ? "M" : " L").Append(Number(x)).Append(' ').Append(Number(y));
        return closed ? path.Append(" Z").ToString() : path.ToString();
    }

    private static double Round(double value) => Math.Round(value, 1);
}

using System.Globalization;

namespace VeloTime.WebUI.Mud.Client.Components.Ui;

/// <summary>
/// Positions on a stadium-shaped oval (two straights joined by half circles), used to draw course layouts.
/// Distance along the course maps to the same fraction of the oval's perimeter, starting at the middle of the
/// home straight (bottom) and running anticlockwise, the direction of travel on a velodrome. Use
/// <see cref="Rotation"/> to turn a layout so its pursuit lines sit in the middle of the straights.
/// </summary>
public static class TrackGeometry
{
    public const double Width = 320, Height = 180, Inset = 20;

    private static double Radius => (Height - 2 * Inset) / 2;
    private static double Straight => Width - 2 * Inset - 2 * Radius;
    public static double Perimeter => 2 * Straight + 2 * Math.PI * Radius;

    /// <summary>The point at <paramref name="fraction"/> (0..1, wrapping) of one lap.</summary>
    public static (double X, double Y) At(double fraction)
    {
        fraction -= Math.Floor(fraction);
        var left = Inset + Radius;
        var right = left + Straight;
        var top = Inset;
        var bottom = Height - Inset;
        var centreY = Height / 2;
        var d = fraction * Perimeter;
        // Home straight, from its middle towards the right bend (anticlockwise on screen).
        var half = Straight / 2;
        if (d <= half) return (left + half + d, bottom);
        d -= half;
        var bend = Math.PI * Radius;
        if (d <= bend)
        {
            var angle = Math.PI / 2 - d / Radius;
            return (right + Radius * Math.Cos(angle), centreY + Radius * Math.Sin(angle));
        }
        d -= bend;
        if (d <= Straight) return (right - d, top);
        d -= Straight;
        if (d <= bend)
        {
            var angle = -Math.PI / 2 - d / Radius;
            return (left + Radius * Math.Cos(angle), centreY + Radius * Math.Sin(angle));
        }
        d -= bend;
        return (left + d, bottom);
    }

    /// <summary>How far round the oval a course is turned so its pursuit lines sit mid-straight, directly opposite each other.</summary>
    /// <remarks>
    /// The pursuit lines are the pair of course points half a lap apart. The one met last before the course start
    /// goes to the middle of the home straight and the other to the middle of the back straight. Without such a pair
    /// the course start stays at the middle of the home straight.
    /// </remarks>
    /// <param name="points">Positions of the course points as fractions of a lap (0..1).</param>
    /// <param name="tolerance">How far from exactly half a lap a pair may be, as a fraction of a lap.</param>
    /// <returns>The fraction to subtract from each position before calling <see cref="At"/>.</returns>
    public static double Rotation(IEnumerable<double> points, double tolerance = 0.02)
    {
        var positions = points.Select(point => point - Math.Floor(point)).Distinct().ToList();
        (double Home, double Miss)? best = null;
        for (var i = 0; i < positions.Count; i++)
        for (var j = i + 1; j < positions.Count; j++)
        {
            var miss = Math.Abs(Math.Abs(positions[j] - positions[i]) - 0.5);
            if (miss > tolerance || (best is { } current && miss >= current.Miss)) continue;
            // The line nearer before the course start (finish) is the one on the home straight.
            var home = Before(positions[i]) <= Before(positions[j]) ? positions[i] : positions[j];
            best = (home, miss);
        }
        return best?.Home ?? 0;

        static double Before(double position) => (1 - position) % 1;
    }

    /// <summary>SVG polyline points from <paramref name="from"/> to <paramref name="to"/> (fractions of a lap).</summary>
    public static string Arc(double from, double to, int steps = 48)
    {
        if (to < from) to += 1;
        var count = Math.Max(2, (int)Math.Ceiling(steps * (to - from)) + 1);
        return string.Join(" ", Enumerable.Range(0, count).Select(i =>
        {
            var (x, y) = At(from + (to - from) * i / (count - 1));
            return $"{x.ToString("0.#", CultureInfo.InvariantCulture)},{y.ToString("0.#", CultureInfo.InvariantCulture)}";
        }));
    }
}

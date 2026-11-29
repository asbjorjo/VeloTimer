using System.Globalization;

namespace VeloTime.WebUI.Mud.Client.Components.Ui;

/// <summary>
/// Positions on a stadium-shaped oval (two straights joined by half circles), used to draw course layouts.
/// Distance along the course maps to the same fraction of the oval's perimeter, starting at the middle of the
/// home straight (bottom) and running anticlockwise, the direction of travel on a velodrome.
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

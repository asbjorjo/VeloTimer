using System.Globalization;
using UnitsNet;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The one distance rule for every WebUI view and info screen: over 10 km (10 mi with feet) in kilometres (miles) with
/// one decimal, over 100 km (100 mi) without decimals, otherwise in metres (feet).
/// </summary>
public static class DistanceFormat
{
    /// <summary>Above this many kilometres (miles) a distance switches from metres (feet).</summary>
    public const double LongDistanceThreshold = 10;
    /// <summary>Above this many kilometres (miles) the decimals go.</summary>
    public const double WholeDistanceThreshold = 100;

    /// <summary>
    /// A distance as value and unit. <paramref name="feet"/> picks feet and miles; <paramref name="format"/> formats the
    /// short (metre or foot) value.
    /// </summary>
    public static (string Value, string Unit) Parts(double metres, bool feet, CultureInfo culture, string format = "G")
    {
        var length = Length.FromMeters(metres);
        var (large, largeUnit) = feet ? (length.Miles, "mi") : (metres / 1000, "km");
        // Decide on the rounded value so the text never reads "10.0 km" while the number shown in metres would be over 10,000.
        var rounded = double.IsFinite(large) ? Math.Abs(Math.Round(large, 1)) : 0;
        if (rounded > WholeDistanceThreshold) return (Math.Round(large, MidpointRounding.AwayFromZero).ToString("N0", culture), largeUnit);
        if (rounded > LongDistanceThreshold) return (large.ToString("N1", culture), largeUnit);
        return ((feet ? length.Feet : length.Meters).ToString(format, culture), feet ? "ft" : "m");
    }
}

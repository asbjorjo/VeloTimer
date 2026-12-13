using System.Globalization;
using System.Text.RegularExpressions;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>
/// The display order for lists of statistics items: the lap first, then by increasing distance, then by name.
/// Where a list carries no distance, it is read from the item name ("200m", "1 km", "Flying 500 m");
/// names without one sort after the items with a known distance.
/// </summary>
public static partial class StatisticsItemOrder
{
    // Ordering only: lists without a distance mode fall back to the conventional item name. Lap semantics (totals, Hall
    // of Fame) come from each facility's layout in Statistics.
    private const string LapName = "Lap";

    public static bool IsLap(string? name) => string.Equals(name?.Trim(), LapName, StringComparison.OrdinalIgnoreCase);

    public static IOrderedEnumerable<T> Sort<T>(IEnumerable<T> source, Func<T, string?> name, Func<T, double?>? distanceMetres = null, Func<T, bool>? isLap = null) =>
        source
            .OrderBy(item => (isLap?.Invoke(item) ?? false) || IsLap(name(item)) ? 0 : 1)
            .ThenBy(item => Distance(name(item), distanceMetres?.Invoke(item)) ?? double.MaxValue)
            .ThenBy(item => name(item) ?? "", StringComparer.CurrentCultureIgnoreCase);

    public static IReadOnlyList<StatisticsItemDTO> Sort(IEnumerable<StatisticsItemDTO> items) =>
        Sort(items, item => item.Name,
            item => item.DistanceMode == StatisticsDistanceMode.CourseLayout || item.Distance <= 0 ? null : item.Distance,
            item => item.DistanceMode == StatisticsDistanceMode.CourseLayout).ToList();

    /// <summary>The known distance when it is positive, otherwise the distance named in <paramref name="name"/>.</summary>
    public static double? Distance(string? name, double? knownMetres = null)
    {
        if (knownMetres is > 0 and < double.MaxValue) return knownMetres;
        if (string.IsNullOrWhiteSpace(name)) return null;
        var match = DistanceInName().Match(name);
        if (!match.Success) return null;
        var value = double.Parse(match.Groups["value"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        return match.Groups["unit"].Value.Equals("km", StringComparison.OrdinalIgnoreCase) ? value * 1000 : value;
    }

    [GeneratedRegex(@"(?<value>\d+(?:[.,]\d+)?)\s*(?<unit>km|m)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DistanceInName();
}

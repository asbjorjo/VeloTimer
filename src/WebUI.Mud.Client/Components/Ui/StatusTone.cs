using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Components.Ui;

/// <summary>Shared status language for loops, transponders, jobs and notices.</summary>
public enum StatusTone { Neutral, Success, Warning, Error, Info, Live }

/// <summary>Result badges in results tables.</summary>
public enum ResultBadge { None, PersonalBest, Record }

/// <summary>One preformatted row in a <see cref="ResultsTable"/>.</summary>
public sealed record ResultsTableRow(
    string Rider,
    string Primary,
    string? Secondary = null,
    string? Facility = null,
    string? Date = null,
    int? Rank = null,
    ResultBadge Badge = ResultBadge.None,
    bool Highlight = false,
    string? Href = null,
    string? DateTitle = null,
    string? Time = null,
    bool DernyPaced = false,
    LeaderboardExclusionKind? Exclusion = null)
{
    /// <summary>A small line under the primary value, such as intermediate times.</summary>
    public string? PrimaryNote { get; init; }
}

/// <summary>An active filter shown as a removable chip in a <see cref="FilterBar"/>.</summary>
public sealed record ActiveFilter(string Label, Func<Task> Remove);

/// <summary>Series colours in theme order: primary, secondary, tertiary, timber, then neutrals.</summary>
public static class ChartColors
{
    public static string[] Palette { get; } =
        ["#1F4FE0", "#E5322D", "#12A5D6", "#C98A4B", "#7C3AED", "#16A34A", "#64748B", "#DB2777"];

    /// <summary>SVG polyline points for a sparkline of <paramref name="values"/> in a box of the given size; gaps are skipped.</summary>
    public static string SparklinePoints(IReadOnlyList<double?> values, double width, double height)
    {
        var present = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        if (present.Count == 0) return "";
        var min = present.Min();
        var span = Math.Max(present.Max() - min, 1e-9);
        var step = values.Count > 1 ? width / (values.Count - 1) : 0;
        return string.Join(" ", values.Select((v, i) => (v, i)).Where(p => p.v.HasValue).Select(p =>
            FormattableString.Invariant($"{p.i * step:0.##},{height - (p.v!.Value - min) / span * height:0.##}")));
    }
}

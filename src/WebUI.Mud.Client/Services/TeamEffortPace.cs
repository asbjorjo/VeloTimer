using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>The same lap in two efforts.</summary>
/// <param name="SoFar">How much later the front of the first one was here, counted from the start; negative is ahead.</param>
public sealed record TeamLapPair(double DistanceMetres, double? First, double? Second, double? SoFar);

/// <summary>What the pacing pages work out from an effort.</summary>
public static class TeamEffortPace
{
    public static bool IsWholeLap(TeamEffortDTO effort, TeamEffortMarkDTO mark) =>
        Math.Abs(mark.DistanceMetres / effort.LapMetres - Math.Round(mark.DistanceMetres / effort.LapMetres)) < 0.01;

    /// <summary>
    /// Whether <see cref="TeamEffortDTO.Standing"/> says anything: without a time for the opening lap, or with fewer than three, it is false either way.
    /// </summary>
    public static bool IsStartKnown(TeamEffortDTO effort)
    {
        var laps = effort.Marks.Where(m => m.LapSeconds is not null).ToList();
        return laps.Count > 2 && laps[0].DistanceMetres <= effort.LapMetres + 2;
    }

    /// <summary>The timed laps, without the opening one after a standing start.</summary>
    public static IReadOnlyList<double> Laps(TeamEffortDTO effort) => effort.Marks
        .Where(m => m.LapSeconds is not null && IsWholeLap(effort, m) && !(effort.Standing && m.DistanceMetres < effort.LapMetres * 1.5))
        .Select(m => m.LapSeconds!.Value).ToList();

    /// <summary>Two efforts on tracks of the same length, lap by lap for as long as both last.</summary>
    public static IReadOnlyList<TeamLapPair> Pair(TeamEffortDTO first, TeamEffortDTO second)
    {
        var others = WholeLaps(second).ToDictionary(l => l.Lap, l => l.Mark);
        return WholeLaps(first).Where(l => l.Lap > 0 && others.ContainsKey(l.Lap)).Select(l =>
            new TeamLapPair(l.Mark.DistanceMetres, l.Mark.LapSeconds, others[l.Lap].LapSeconds, l.Mark.Seconds - others[l.Lap].Seconds)).ToList();

        static IEnumerable<(int Lap, TeamEffortMarkDTO Mark)> WholeLaps(TeamEffortDTO effort) =>
            effort.Marks.Where(m => IsWholeLap(effort, m)).Select(m => ((int)Math.Round(m.DistanceMetres / effort.LapMetres), m));
    }

    /// <summary>Loops are not exactly a kilometre apart; the distance asked for is.</summary>
    public static int Kilometres(double metres) => (int)Math.Round(metres / 1000) * 1000;

    /// <summary>
    /// The scale of a chart of lap times. Not from zero: the differences are tenths of a second. At least half a second high, so
    /// that an even pace looks even.
    /// </summary>
    public static (double Min, double Max, IReadOnlyList<double> Ticks) Scale(IEnumerable<double> times)
    {
        var all = times.ToList();
        var (low, high) = (all.Min(), all.Max());
        var spare = Math.Max(0, 0.5 - (high - low)) / 2;
        (low, high) = (low - spare, high + spare);
        var step = new[] { 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50 }.FirstOrDefault(s => (high - low) / s <= 5, 100);
        var (min, max) = (Math.Floor(low / step + 1e-9) * step, Math.Ceiling(high / step - 1e-9) * step);
        return (min, max, Enumerable.Range(0, (int)Math.Round((max - min) / step) + 1).Select(i => min + i * step).ToList());
    }

    public static IEnumerable<double> Distances(double from, double to)
    {
        var step = new[] { 250, 500, 1000, 2000, 5000, 10000 }.FirstOrDefault(s => (to - from) / s <= 5, 20000);
        for (var at = Math.Ceiling(from / step) * step; at <= to + 1; at += step) yield return at;
    }
}

/// <summary>
/// A team's target spread over the laps of an effort: the opening lap, when the target has one and the start was standing, and then
/// every lap the same. After a flying start the first lap is like the others, so the time is that much lower.
/// </summary>
public sealed class TeamSchedule
{
    private readonly double _lapMetres;
    private readonly double? _opening;

    public TeamSchedule(TeamTargetDTO target, double metres, double lapMetres, bool standing)
    {
        _lapMetres = lapMetres;
        LapSeconds = Lap(target.DistanceMetres, lapMetres, target.Seconds, target.OpeningLapSeconds);
        _opening = standing ? target.OpeningLapSeconds : null;
        Flying = target.OpeningLapSeconds is not null && !standing;
        // Of the distance ridden: on a track of odd length it is not quite the target's.
        Seconds = _opening is { } first ? first + (metres - lapMetres) / lapMetres * LapSeconds : metres / lapMetres * LapSeconds;
    }

    /// <summary>Every lap, after the opening one if there is one.</summary>
    public double LapSeconds { get; }
    /// <summary>The team time to ride at that pace.</summary>
    public double Seconds { get; }
    /// <summary>The target is from a standing start, and this effort was not.</summary>
    public bool Flying { get; }

    /// <summary>When to be there; null inside the opening lap, which is not even.</summary>
    public double? At(double metres) => _opening is not { } first ? metres / _lapMetres * LapSeconds
        : metres < _lapMetres - 1 ? null : first + (metres - _lapMetres) / _lapMetres * LapSeconds;

    public static double Lap(double metres, double lapMetres, double seconds, double? opening) =>
        (seconds - (opening ?? 0)) / (metres - (opening is null ? 0 : lapMetres)) * lapMetres;
}

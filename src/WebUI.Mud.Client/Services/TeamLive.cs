using System.Globalization;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>The live view of a riding team, and its stream: <c>api/</c> + path in the BFF, <c>api/statistics/</c> + path in the Statistics API.</summary>
public static class TeamLiveRoutes
{
    public static string Path(Guid teamId, int metres, DateTimeOffset? start) => $"teams/{teamId:D}/live{Query(metres, start)}";
    public static string Page(Guid teamId, int metres = 4000, DateTimeOffset? start = null) => $"{RiderRoutes.Team(teamId)}/live{Query(metres, start)}";

    private static string Query(int metres, DateTimeOffset? start) => $"?metres={metres.ToString(CultureInfo.InvariantCulture)}"
        + (start is { } at ? $"&start={Uri.EscapeDataString(at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" : "");
}

/// <summary>What the live view works out from an effort under way.</summary>
public static class TeamLivePace
{
    /// <summary>An opening lap this much slower than the target's laps is from a standing start.</summary>
    private const double StandingRatio = 1.15;

    /// <summary>
    /// The target spread over the laps, or null while the opening lap that tells which start it was is not timed. The Statistics API knows
    /// after three laps; until then the target tells how slow a standing start would look.
    /// </summary>
    public static TeamSchedule? Schedule(TeamLiveEffortDTO effort, TeamTargetDTO? target)
    {
        if (target is null) return null;
        var flying = new TeamSchedule(target, effort.DistanceMetres, effort.LapMetres, standing: false);
        if (target.OpeningLapSeconds is null || effort.Rolling) return flying;
        var laps = effort.Marks.Where(m => m.LapSeconds is not null).ToList();
        if (laps.Count == 0 || laps[0].DistanceMetres > effort.LapMetres + 2) return null;
        var standing = laps.Count > 2 ? effort.Standing : laps[0].LapSeconds > StandingRatio * flying.LapSeconds;
        return standing ? new(target, effort.DistanceMetres, effort.LapMetres, standing: true) : flying;
    }

    /// <summary>The opening lap is ridden and a loop missed it: this effort never tells which start it was.</summary>
    public static bool IsStartUnknown(TeamLiveEffortDTO effort) =>
        effort.RiddenMetres > effort.LapMetres + 2 && !(effort.Marks.FirstOrDefault(m => m.LapSeconds is not null)?.DistanceMetres <= effort.LapMetres + 2);

    /// <summary>
    /// How far behind (+) or ahead (−) of the target the front was where it was last timed; at the finish the team time counts. Null before
    /// there is anything to compare.
    /// </summary>
    public static double? Against(TeamLiveEffortDTO effort, TeamSchedule? schedule)
    {
        if (schedule is null) return null;
        if (effort.Finished) return effort.Seconds - schedule.Seconds;
        var mark = effort.Marks.LastOrDefault(m => m.Seconds is not null && m.DistanceMetres > 0);
        return mark?.Seconds - (mark is null ? null : schedule.At(mark.DistanceMetres));
    }

    /// <summary>The lap that ended last, wherever on the track.</summary>
    public static TeamEffortMarkDTO? LastLap(TeamLiveEffortDTO effort) => effort.Marks.LastOrDefault(m => m.LapSeconds is not null);

    /// <summary>The group the coach follows, by who was in it: the one that shares most riders with it, or the largest.</summary>
    public static TeamLiveEffortDTO? Pick(IReadOnlyList<TeamLiveEffortDTO> efforts, IReadOnlyCollection<Guid> followed) =>
        efforts.OrderByDescending(e => e.Line.Count(p => followed.Contains(p.Rider))).FirstOrDefault();

    /// <summary>
    /// Who the coach follows from now on, as riders come and go. Another group on show while theirs is gone is not followed, unless it was
    /// given a start: the start belongs to the group that was riding then. Nobody is followed while there are several to pick from.
    /// </summary>
    public static IReadOnlyCollection<Guid> Follow(IReadOnlyList<TeamLiveEffortDTO> efforts, IReadOnlyCollection<Guid> followed, bool started)
    {
        if (Pick(efforts, followed) is not { } shown) return followed;
        var theirs = shown.Line.Any(p => followed.Contains(p.Rider));
        return theirs || started || followed.Count == 0 && efforts.Count == 1 ? shown.Line.Select(p => p.Rider).ToList() : followed;
    }

    /// <summary>Two slow laps without a reading: they are not in a line any more.</summary>
    public static bool HasStopped(TeamLiveEffortDTO effort, DateTimeOffset now) => !effort.Finished && (now - effort.LastPass).TotalSeconds > 2 * effort.LapMetres / 5.5;
}

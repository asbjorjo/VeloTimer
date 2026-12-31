using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Pacing;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// What a riding team is riding together now (api/team-efforts-contract.md "Live"), worked out from the same rides and with the same
/// limits on what a rider shares as the pacing page.
/// </summary>
internal static class TeamLiveReader
{
    /// <summary>How long the last effort stays, to talk it through.</summary>
    internal static readonly TimeSpan Recent = TimeSpan.FromMinutes(30);
    /// <summary>Groups that were last read at most this far apart ride at the same time.</summary>
    private static readonly TimeSpan SameTime = TimeSpan.FromSeconds(60);
    /// <summary>A start this long after the last reading is for the next time they ride in a line.</summary>
    private static readonly TimeSpan StartReach = TimeSpan.FromSeconds(30);

    /// <param name="start">When the effort was started; the nearest loop counts. Null, or before the riders were in a line, is where the line began.</param>
    internal static async Task<TeamLiveDTO> ReadAsync(StatisticsDbContext storage, FacilityGate gate, LiveScope scope, RidingTeamDTO team, DateTime nowUtc,
        int metres, DateTime? start, CancellationToken cancellationToken)
    {
        var found = new List<(Guid Facility, TeamTrack Track, TeamStretch Stretch)>();
        Guid? off = null;
        foreach (var ride in await TeamEffortEndpoints.RidesAsync(storage, gate, team, nowUtc - Recent, nowUtc, cancellationToken))
        {
            if (!scope.Facilities.Allows(ride.FacilityId)
                || await TeamEffortEndpoints.LineAsync(storage, ride, cancellationToken, TeamLine.JoinMetres) is not { Track: { } track } line) continue;
            var recent = line.Stretches.Where(s => s.End >= nowUtc - Recent && !(s.End + StartReach < start)).ToList();
            if (recent.Count == 0) continue;
            if (scope.LiveTimingOff.Contains(ride.FacilityId)) off = ride.FacilityId;
            else found.AddRange(recent.Select(s => (ride.FacilityId, track, s)));
        }
        if (found.Count == 0) return new([], off);
        var latest = found.Max(f => f.Stretch.End);
        // Each rider's latest line: a group that is done stays to be talked through while another one rides.
        var shown = new List<(Guid Facility, TeamTrack Track, TeamStretch Stretch)>();
        foreach (var next in found.OrderByDescending(f => f.Stretch.End).ThenByDescending(f => f.Stretch.Riders.Count))
            if (!shown.Any(s => s.Stretch.Riders.Any(next.Stretch.Riders.Contains))) shown.Add(next);
        return new(shown.OrderByDescending(f => f.Stretch.End >= latest - SameTime ? DateTime.MaxValue : f.Stretch.End)
            .ThenByDescending(f => f.Stretch.Riders.Count).ThenBy(f => f.Stretch.Start).Select(f => Effort(f.Facility, f.Track, f.Stretch, metres, start)).ToList());
    }

    private static TeamLiveEffortDTO Effort(Guid facility, TeamTrack track, TeamStretch stretch, int metres, DateTime? start)
    {
        var passes = stretch.Passes;
        var first = start is { } at ? Enumerable.Range(0, passes.Count).MinBy(i => Math.Abs((passes[i].Time - at).Ticks)) : 0;
        var (distance, finished, effort) = TeamLine.Running(track, stretch, first, metres);
        // While the leader's time is on its way, the line at the loop before is the last one known.
        var last = effort.Passes.Count - 1;
        while (last > 0 && effort.Passes[last].Leader is null) last--;
        var latest = first + effort.Passes.Count >= passes.Count;
        return new(RiderSessionEndpoints.Utc(effort.Start), RiderSessionEndpoints.Utc(effort.End), facility, track.LapMetres, distance, effort.Window.Metres, finished,
            effort.Window.Seconds, effort.Window.TimedRider, first > 0, effort.Standing, effort.HalfLaps, Loop(first - 1), Loop(first + 1),
            effort.Marks.Select(m => new TeamEffortMarkDTO(m.Metres, m.Seconds, m.LapSeconds, m.HalfLapSeconds)).ToList(),
            effort.Turns.Select(t => new TeamEffortTurnDTO(t.Rider, t.StartMetres, t.Metres, t.LapSeconds, t.LapChange, t.ChangeCost, t.BackOnSeconds)).ToList(),
            effort.Passes[last].Places.Select(p => new TeamEffortPlaceDTO(p.Rider, TeamEffortEndpoints.State(Now(p)), p.Gap)).ToList());

        DateTimeOffset? Loop(int i) => i >= 0 && i < passes.Count ? RiderSessionEndpoints.Utc(passes[i].Time) : null;

        // Nothing comes after the latest loop to tell a rider who stopped from one it has not read: whoever was in the line before it still is.
        // Riders who went on after the finish have told it.
        TeamRiderState Now(TeamPlace place) => latest && place.State == TeamRiderState.Away && last > 0
            && effort.Passes[last - 1].Places.Any(p => p.Rider == place.Rider && p.State is TeamRiderState.InLine or TeamRiderState.NotTimed)
            ? TeamRiderState.NotTimed : place.State;
    }
}

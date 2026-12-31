namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// Event types of a riding team's live stream (<c>GET /teams/{teamId}/live</c>, api/team-efforts-contract.md "Live"). <see cref="Team"/> is a
/// <see cref="TeamLiveDTO"/> that replaces the one before; <see cref="Heartbeat"/> is an empty object.
/// </summary>
public static class TeamLiveEvents
{
    public const string Team = "team";
    public const string Heartbeat = RiderLiveEvents.Heartbeat;
}

/// <summary>What a riding team is riding together now, or rode last.</summary>
/// <param name="Efforts">One for each group riding at the same time, the largest first. Empty when nothing was ridden together lately.</param>
/// <param name="LiveTimingOffFacilityId">Set, without efforts, when the team rides where a facility admin switched live timing off.</param>
public sealed record TeamLiveDTO(IReadOnlyList<TeamLiveEffortDTO> Efforts, Guid? LiveTimingOffFacilityId = null);

/// <summary>An effort as far as it has come. Times are seconds, distances metres from its start.</summary>
/// <param name="LastPass">When the front was last read.</param>
/// <param name="DistanceMetres">What it is ridden over: the distance asked for, or the nearest whole laps.</param>
/// <param name="RiddenMetres">How far the team has come.</param>
/// <param name="Finished">The distance is ridden. What the team rides after it is not in here.</param>
/// <param name="Seconds">First rider over the start to <paramref name="TimedRider"/> over the finish. Null until it is finished and read.</param>
/// <param name="Rolling">The riders were in a line before the start, so it is no standing one.</param>
/// <param name="Standing">The first lap was so slow that it looks like a standing start. Known after three laps.</param>
/// <param name="HalfLaps">The track has a loop half a lap from the start, so <paramref name="Marks"/> are half laps.</param>
/// <param name="Earlier">The loop before the start, to start there instead; null when there is none.</param>
/// <param name="Later">The loop after the start; null when there is none yet.</param>
/// <param name="Marks">The front of the team at every lap or half lap.</param>
/// <param name="Turns">The last one is still going on.</param>
/// <param name="Line">Everyone in the effort where the front was last read: those with a time in the order they crossed, then the rest.</param>
public sealed record TeamLiveEffortDTO(DateTimeOffset Start, DateTimeOffset LastPass, Guid FacilityId, double LapMetres, double DistanceMetres,
    double RiddenMetres, bool Finished, double? Seconds, int TimedRider, bool Rolling, bool Standing, bool HalfLaps, DateTimeOffset? Earlier,
    DateTimeOffset? Later, IReadOnlyList<TeamEffortMarkDTO> Marks, IReadOnlyList<TeamEffortTurnDTO> Turns, IReadOnlyList<TeamEffortPlaceDTO> Line);

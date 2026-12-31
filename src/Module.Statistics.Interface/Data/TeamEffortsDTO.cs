namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>What a riding team rode together in a period (docs/team-pursuit-plan.md), the fastest first.</summary>
/// <param name="Efforts">One for each stretch in which at least two of the team's riders rode in a line.</param>
/// <param name="More">There were more than <see cref="TeamEffortLimits.MaxListed"/>; the slowest are left out.</param>
public sealed record TeamEffortsDTO(IReadOnlyList<TeamEffortSummaryDTO> Efforts, bool More);

public static class TeamEffortLimits
{
    public const int MaxDays = 31;
    public const int MaxListed = 100;
    /// <summary>The distances an effort can be worked out over, besides the whole stretch: the first that fits is suggested.</summary>
    public static readonly IReadOnlyList<int> Distances = [4000, 3000, 2000, 1000];
    /// <summary>Average speeds a target may ask for, in metres per second.</summary>
    public const double MinTargetSpeed = 5.5, MaxTargetSpeed = 25;
    public const double MinOpeningLapSeconds = 5;

    public const int MaxNameLength = 80, MaxNoteLength = 1000;

    /// <summary>Whether a team can aim for this: a speed people ride at, and an opening lap that leaves time for the rest.</summary>
    public static bool IsTarget(int metres, double seconds, double? openingLap) => Distances.Contains(metres)
        && metres / seconds is >= MinTargetSpeed and <= MaxTargetSpeed && openingLap is null or >= MinOpeningLapSeconds && !(openingLap > seconds / 2);
}

/// <summary>What a riding team aims for over one of <see cref="TeamEffortLimits.Distances"/>, the same for all its efforts.</summary>
/// <param name="Seconds">The team time.</param>
/// <param name="OpeningLapSeconds">The first lap from a standing start; null when every lap is to be the same.</param>
public sealed record TeamTargetDTO(int DistanceMetres, double Seconds, double? OpeningLapSeconds);

/// <inheritdoc cref="TeamTargetDTO"/>
public sealed record SaveTeamTargetRequest(double Seconds, double? OpeningLapSeconds);

/// <summary>What the team calls a stretch and wrote about it; both null when it has neither.</summary>
public sealed record TeamEffortNoteDTO(string? Name, string? Note);

/// <summary>The fastest part of a stretch over one of <see cref="TeamEffortLimits.Distances"/>.</summary>
/// <param name="Start">The first rider over the first loop; with <paramref name="DistanceMetres"/> it names the effort.</param>
/// <param name="Seconds">First rider over the start to <paramref name="TimedRider"/> over the finish.</param>
/// <param name="TimedRider">3, or 2 for a pair and a team that is down to two at the finish.</param>
/// <param name="LapSeconds">The average lap of that time.</param>
/// <param name="Riders">Who rode in the line, by user id.</param>
/// <param name="StretchMetres">How far they rode together in all.</param>
/// <param name="Name">What the team calls the stretch.</param>
public sealed record TeamEffortSummaryDTO(DateTimeOffset Start, double DistanceMetres, double Seconds, int TimedRider, double LapSeconds,
    Guid FacilityId, IReadOnlyList<Guid> Riders, double StretchMetres, string? Name = null);

/// <summary>
/// The pacing of one effort. Times are seconds, distances metres from its start. Nothing in it tells who else was on the track.
/// </summary>
/// <param name="Seconds">Null when the loop missed a rider who decides the time.</param>
/// <param name="AirDensity">In kg/m³ halfway; null when unknown.</param>
/// <param name="Standing">The first lap was so slow that it looks like a standing start. An estimate.</param>
/// <param name="HalfLaps">The track has a loop half a lap from the start, so <paramref name="Marks"/> are half laps.</param>
/// <param name="OthersInLine">Somebody who is not in the team, or does not share the ride, rode in the line or just ahead of it.</param>
/// <param name="Derny">A derny was on the track.</param>
/// <param name="Choices">The fastest effort over each distance in the same stretch, and the whole stretch last.</param>
/// <param name="Earlier">The start one lap earlier over the same distance; null when there is none.</param>
/// <param name="Later">The start one lap later over the same distance; null when there is none.</param>
/// <param name="Marks">The front of the team at every lap or half lap.</param>
/// <param name="Riders">Most time in front first.</param>
/// <param name="Passes">The line at every loop.</param>
/// <param name="Name">What the team calls the stretch.</param>
/// <param name="Note">What the team wrote about the stretch.</param>
/// <param name="Power">The riders whose power the caller may see and who recorded it, in the order of <paramref name="Riders"/>.</param>
public sealed record TeamEffortDTO(DateTimeOffset Start, DateTimeOffset End, Guid FacilityId, double DistanceMetres, double? Seconds, int TimedRider,
    double LapMetres, double? AirDensity, bool AirDensityEstimated, bool Standing, bool HalfLaps, bool OthersInLine, bool Derny,
    IReadOnlyList<TeamEffortChoiceDTO> Choices, DateTimeOffset? Earlier, DateTimeOffset? Later, IReadOnlyList<TeamEffortMarkDTO> Marks,
    IReadOnlyList<TeamEffortTurnDTO> Turns, IReadOnlyList<TeamEffortRiderDTO> Riders, IReadOnlyList<TeamEffortPassDTO> Passes,
    string? Name = null, string? Note = null, IReadOnlyList<TeamEffortPowerDTO>? Power = null);

/// <summary>What a rider put out in the effort, in whole watts, from their own recording. It covers the time in the line only.</summary>
/// <param name="FrontWatts">From loop to loop in front; null when they led too little.</param>
/// <param name="LineWatts">From loop to loop behind somebody.</param>
/// <param name="Places">Behind somebody, by place in the line.</param>
/// <param name="ClockMatched">The recording's speed fits the loops, so its clock does too. Otherwise the watts can be a few seconds out of place.</param>
/// <param name="Shared">The team sees it too; false for the caller's own power that they don't share.</param>
public sealed record TeamEffortPowerDTO(Guid Rider, double Watts, double? FrontWatts, double? LineWatts, IReadOnlyList<TeamPlacePowerDTO> Places,
    bool ClockMatched, bool Shared);

/// <param name="Place">2 is right behind the leader.</param>
public sealed record TeamPlacePowerDTO(int Place, double Watts);

/// <param name="Whole">The whole stretch, which is asked for without a distance.</param>
public sealed record TeamEffortChoiceDTO(DateTimeOffset Start, double DistanceMetres, double? Seconds, bool Whole);

/// <summary>The first rider over the line at a distance, whoever it is. A time is null where the loop may have missed them.</summary>
/// <param name="Seconds">Since the start.</param>
/// <param name="LapSeconds">The lap that ends here.</param>
/// <param name="HalfLapSeconds">The half lap that ends here.</param>
public sealed record TeamEffortMarkDTO(double DistanceMetres, double? Seconds, double? LapSeconds, double? HalfLapSeconds);

/// <summary>From the loop where a rider was first to lead until the next rider's.</summary>
/// <param name="LapSeconds">The average lap in front, without the gap the next leader had.</param>
/// <param name="LapChange">The average lap against the turn before; negative is faster.</param>
/// <param name="ChangeSeconds">The half lap in which the rider took over against the mean of the half laps on either side, without
/// the gaps the new leaders had; positive is speed lost.</param>
/// <param name="BackOnSeconds">From the rider's last loop in front until they are last in the line.</param>
/// <param name="Watts">The rider's power in front in this turn, when the caller may see it.</param>
public sealed record TeamEffortTurnDTO(Guid Rider, double StartMetres, double DistanceMetres, double? LapSeconds, double? LapChange,
    double? ChangeSeconds, double? BackOnSeconds, double? Watts = null);

/// <param name="FrontShare">Of the distance, 0 to 1.</param>
/// <param name="AverageGap">Seconds behind the rider ahead while in the line.</param>
/// <param name="LeftAtMetres">Where the rider was more than a second behind and stayed so; null when they stayed in the line.</param>
/// <param name="NotTimed">Loops that missed the rider.</param>
public sealed record TeamEffortRiderDTO(Guid Rider, double FrontShare, double? FrontLapSeconds, double? AverageGap, double? LeftAtMetres, int NotTimed);

/// <param name="Places">Everyone in the effort: those with a time in the order they crossed, then the rest.</param>
public sealed record TeamEffortPassDTO(double DistanceMetres, double? Seconds, IReadOnlyList<TeamEffortPlaceDTO> Places);

/// <param name="State">One of <see cref="TeamPlaceStates"/>.</param>
/// <param name="Gap">Seconds behind the rider ahead; null for the first one and without a time.</param>
public sealed record TeamEffortPlaceDTO(Guid Rider, string State, double? Gap);

public static class TeamPlaceStates
{
    /// <summary>Within a second of the rider ahead.</summary>
    public const string InLine = "InLine";
    /// <summary>On the track, but not in the line.</summary>
    public const string Off = "Off";
    /// <summary>Was there, but the loop did not read them.</summary>
    public const string NotTimed = "NotTimed";
    /// <summary>Had not started, or had stopped.</summary>
    public const string Away = "Away";
}

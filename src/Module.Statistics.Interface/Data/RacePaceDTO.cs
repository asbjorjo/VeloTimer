namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// The time a rider can expect over a distance in given air, from their own recent efforts (api/race-pace-contract.md).
/// </summary>
/// <param name="Start">One of <see cref="RaceStarts"/>.</param>
/// <param name="LapMetres">The lap length the schedule is laid for.</param>
/// <param name="TrackId">The facility raced at; null for a track VeloTime does not have.</param>
/// <param name="NoneReason">Why there is no prediction, one of <see cref="NoRacePaceReasons"/>; null when there is one.</param>
/// <param name="OtherStartEfforts">Efforts seen that had the other start type.</param>
/// <param name="Reference">The race's air; null when it is unknown.</param>
/// <param name="RangeFrom">The fast end of the realistic range, meant to hold about 8 in 10 races.</param>
/// <param name="RangeTo">The slow end of the range.</param>
/// <param name="AirEffectSeconds">The expected time less the mean time of the efforts as ridden; negative is faster.</param>
/// <param name="Target">The time asked for, which the splits are for instead of the expected time.</param>
/// <param name="Efforts">The efforts used and those passed over, used first, then best first.</param>
public sealed record RacePaceDTO(Guid StatisticsItemId, double DistanceMetres, string Start, double LapMetres, Guid? TrackId,
    string? NoneReason, int OtherStartEfforts, RiderConditionsReferenceDTO? Reference, TimeSpan? Expected, TimeSpan? RangeFrom,
    TimeSpan? RangeTo, double? AirEffectSeconds, TimeSpan? Target, bool TargetOutsideRange, IReadOnlyList<RacePaceSplitDTO> Splits,
    IReadOnlyList<RacePaceEffortDTO> Efforts);

/// <summary>A lap line, or the finish, in the schedule.</summary>
/// <param name="Time">The running time there.</param>
/// <param name="Lap">The time since the split before.</param>
public sealed record RacePaceSplitDTO(double DistanceMetres, TimeSpan Time, TimeSpan Lap);

/// <summary>An effort the prediction used or passed over.</summary>
/// <param name="MovedDuration">Its time moved to the race's air; null when either density is unknown.</param>
/// <param name="Start">One of <see cref="RaceStarts"/>; null when its passings are incomplete.</param>
/// <param name="Race">Marked as raced by the rider or a coach.</param>
/// <param name="Reason">Why it was not used, one of <see cref="RaceEffortReasons"/>; null when used.</param>
public sealed record RacePaceEffortDTO(Guid EntryId, Guid SessionId, Guid FacilityId, DateTimeOffset TimeEnd, TimeSpan Duration,
    double? AirDensity, TimeSpan? MovedDuration, string? Start, bool Race, bool Used, string? Reason);

/// <summary>A rider's best result of each session of the last year, newest first, to mark races in.</summary>
public sealed record RaceEffortsDTO(IReadOnlyList<RaceEffortDTO> Efforts);

/// <summary>A result that may have been a race.</summary>
/// <param name="Race">Marked as raced by the rider or a coach. A session with a marked result lists that one.</param>
public sealed record RaceEffortDTO(Guid EntryId, Guid SessionId, Guid FacilityId, DateTimeOffset TimeEnd, TimeSpan Duration, bool Race);

/// <summary>How a race starts.</summary>
public static class RaceStarts
{
    public const string Standing = "Standing";
    public const string Flying = "Flying";
}

/// <summary>Why there is no race pace.</summary>
public static class NoRacePaceReasons
{
    public const string NoEfforts = "NoEfforts";
    public const string AirDensity = "AirDensity";
    public const string Outdoor = "Outdoor";
}

/// <summary>Why an effort was not used for a race pace.</summary>
public static class RaceEffortReasons
{
    public const string Drafting = "Drafting";
    public const string Derny = "Derny";
    public const string OtherStart = "OtherStart";
    /// <summary>Starts slowly like a standing start, but far slower than the rider's flying efforts, as a warm-up is.</summary>
    public const string Slow = "Slow";
    public const string AirDensity = "AirDensity";
    public const string Outdoor = "Outdoor";
    public const string Incomplete = "Incomplete";
    public const string Excluded = "Excluded";
}

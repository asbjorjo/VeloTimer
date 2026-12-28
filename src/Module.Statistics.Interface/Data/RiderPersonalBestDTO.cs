namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// A rider's all-time personal bests: their best valid result for every statistics item they have ridden at a visible
/// facility, plus their lap count. Quantities use SI units; times have UTC offsets.
/// </summary>
/// <param name="Bests">One row per statistics item, shortest item distance first.</param>
/// <param name="LapCount">Valid laps at the facilities ridden, each facility's lap from its layout, or null when there is no lap item or it cannot be resolved now.</param>
/// <param name="LapDistanceMetres">The distance of those laps, or null with <paramref name="LapCount"/>.</param>
public sealed record RiderPersonalBestsDTO(IReadOnlyList<RiderPersonalBestDTO> Bests, long? LapCount, double? LapDistanceMetres);

/// <summary>A rider's personal best for one statistics item.</summary>
/// <param name="StatisticsItemId">The statistics item.</param>
/// <param name="Name">The item's name.</param>
/// <param name="ItemDistanceMetres">The item's fixed distance; 0 when it follows the course layout (a lap).</param>
/// <param name="RankBySpeed">Results rank by speed rather than duration, because the distance differs between
/// facilities (course-layout items such as a lap).</param>
/// <param name="ValidCount">The rider's valid results for the item.</param>
/// <param name="Best">The best of them.</param>
public sealed record RiderPersonalBestDTO(
    Guid StatisticsItemId,
    string Name,
    double ItemDistanceMetres,
    bool RankBySpeed,
    long ValidCount,
    RiderPersonalResultDTO Best);

/// <summary>One valid result of the rider: when (end of the effort) and where (facility). Speed is metres per second.</summary>
/// <param name="EntryId">The result.</param>
/// <param name="SessionId">The riding session it belongs to.</param>
/// <param name="FacilityId">The facility it was ridden at.</param>
/// <param name="TimeEnd">When the effort ended.</param>
/// <param name="Duration">The time.</param>
/// <param name="Speed">Average speed in metres per second.</param>
/// <param name="DistanceMetres">The distance ridden, when known.</param>
/// <param name="DernyPaced">Ridden while a derny was on track at the facility.</param>
/// <param name="LeaderboardExclusion">Why the result does not count on leaderboards, or null when it does.</param>
public sealed record RiderPersonalResultDTO(
    Guid EntryId,
    Guid SessionId,
    Guid FacilityId,
    DateTimeOffset TimeEnd,
    TimeSpan Duration,
    double Speed,
    double? DistanceMetres,
    bool DernyPaced = false,
    LeaderboardExclusionKind? LeaderboardExclusion = null)
{
    /// <summary>Intermediate times inside the result, in passing order (see <see cref="StatisticsIntermediateTimeDTO"/>).
    /// Empty when the configuration has no intermediate course points or the result passed none of them.</summary>
    public IReadOnlyList<StatisticsIntermediateTimeDTO> Intermediates { get; init; } = [];
}

/// <summary>A rider's best results for one statistics item, best first. Results never overlap in time, so one effort
/// that several sliding windows measure counts once.</summary>
public sealed record RiderItemTopResultsDTO(Guid StatisticsItemId, bool RankBySpeed, IReadOnlyList<RiderPersonalResultDTO> Results);

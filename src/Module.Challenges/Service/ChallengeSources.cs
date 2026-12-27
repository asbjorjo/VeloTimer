using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.Module.Challenges.Service;

/// <param name="IsPublished">The facility's Website subscription is in effect.</param>
public sealed record FacilityInfo(Guid Id, string Name, SportType Sport, bool IsPublished);

/// <summary>Every facility VeloTime knows, read fresh. Throws <see cref="ChallengeSourceException"/> when it cannot be.</summary>
public interface IChallengeFacilitySource
{
    /// <summary>The facilities whose Website subscription is in effect.</summary>
    Task<IReadOnlyCollection<Guid>> PublishedAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<FacilityInfo>> ListAsync(CancellationToken cancellationToken);
}

/// <param name="RiderIds">Null for everyone with public statistics.</param>
public sealed record ScoreQuery(ChallengeMetric Metric, Guid? StatisticsItemId, IReadOnlyList<Guid> FacilityIds, DateTime FromUtc,
    DateTime ToUtc, string TimeZone, IReadOnlyList<Guid>? RiderIds);

public sealed record RiderScore(Guid UserId, double Score, long? Laps, double? DistanceMetres, DateTime? ResultAtUtc, bool IsPublic);

public sealed record ScoreReading(string? ItemName, bool RecomputePending, IReadOnlyList<RiderScore> Riders);

public sealed record RiderName(string Name, bool IsPublic);

/// <summary>Statistics, which does all the counting. Throws <see cref="ChallengeSourceException"/> when it cannot answer.</summary>
public interface IChallengeScoreSource
{
    Task<ScoreReading> ReadAsync(ScoreQuery query, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, RiderName>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>The item's name, or null when there is no such item.</summary>
    Task<string?> ItemNameAsync(Guid statisticsItemId, CancellationToken cancellationToken);
}

/// <param name="problem">A <see cref="ChallengeProblems"/> code.</param>
public sealed class ChallengeSourceException(string problem, Exception inner) : Exception(problem, inner)
{
    public string Problem { get; } = problem;
}

using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Service;
using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Facilities.Interface.Data;
using SportType = VeloTime.Module.Facilities.Interface.Sports.SportType;
using VeloTime.Module.Statistics.Client;
using FacilityFeatures = VeloTime.Module.Facilities.Interface.FacilityFeatures;

namespace VeloTime.Module.Challenges.Api;

internal sealed class FacilitiesChallengeFacilitySource(IFacilitiesClient facilities, IFacilityVisibility visibility, TimeProvider clock)
    : IChallengeFacilitySource
{
    public async Task<IReadOnlyCollection<Guid>> PublishedAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await visibility.VisibleFacilitiesAsync(FacilityFeatures.Website, clock, cancellationToken)).ToHashSet();
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ChallengeSourceException(ChallengeProblems.FacilitiesUnavailable, e);
        }
    }

    public async Task<IReadOnlyList<FacilityInfo>> ListAsync(CancellationToken cancellationToken)
    {
        try
        {
            var published = (await visibility.VisibleFacilitiesAsync(FacilityFeatures.Website, clock, cancellationToken)).ToHashSet();
            return (await facilities.ListFacilitiesAsync(null, cancellationToken))
                .Select(f => new FacilityInfo(f.Id, f.Name, Enum.Parse<SportType>(f.CurrentSport.ToString()), published.Contains(f.Id))).ToList();
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ChallengeSourceException(ChallengeProblems.FacilitiesUnavailable, e);
        }
    }
}

/// <summary>Reads Statistics with the Challenges service client (<c>velotime.challenges.api</c>, realm role <c>challenges-api</c>).</summary>
internal sealed class StatisticsChallengeScoreSource(IStatisticsClient statistics) : IChallengeScoreSource
{
    public Task<ScoreReading> ReadAsync(ScoreQuery query, CancellationToken cancellationToken) => Ask(async () =>
    {
        var answer = await statistics.GetChallengeScoresAsync(new ChallengeScoresRequest
        {
            Metric = (int)(query.Metric switch
            {
                ChallengeMetric.Laps => Statistics.Interface.Data.ChallengeScoreMetric.Laps,
                ChallengeMetric.Distance => Statistics.Interface.Data.ChallengeScoreMetric.Distance,
                ChallengeMetric.ActiveDays => Statistics.Interface.Data.ChallengeScoreMetric.ActiveDays,
                ChallengeMetric.BestTime => Statistics.Interface.Data.ChallengeScoreMetric.BestTime,
                _ => throw new ArgumentOutOfRangeException(nameof(query))
            }),
            StatisticsItemId = query.StatisticsItemId, FacilityIds = [.. query.FacilityIds], From = query.FromUtc, To = query.ToUtc,
            TimeZone = query.TimeZone, ExcludeDernyPaced = true, RiderIds = query.RiderIds is null ? null : [.. query.RiderIds]
        }, cancellationToken);
        return new ScoreReading(answer.ItemName, answer.RecomputePending, answer.Riders.Select(r =>
            new RiderScore(r.RiderId, r.Score, r.Laps, r.DistanceMetres, r.ResultAt?.UtcDateTime, r.IsPublic)).ToList());
    }, cancellationToken);

    public Task<IReadOnlyDictionary<Guid, RiderName>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        Ask<IReadOnlyDictionary<Guid, RiderName>>(async () =>
            (await statistics.GetChallengeRiderNamesAsync(new ChallengeRiderNamesRequest { RiderIds = [.. userIds] }, cancellationToken))
                .ToDictionary(r => r.RiderId, r => new RiderName(r.Name, r.IsPublic)), cancellationToken);

    public Task<string?> ItemNameAsync(Guid statisticsItemId, CancellationToken cancellationToken) => Ask<string?>(async () =>
    {
        try { return (await statistics.GetChallengeItemAsync(statisticsItemId, cancellationToken)).Name; }
        catch (Statistics.Client.ApiException e) when (e.StatusCode == StatusCodes.Status404NotFound) { return null; }
    }, cancellationToken);

    private static async Task<T> Ask<T>(Func<Task<T>> read, CancellationToken cancellationToken)
    {
        try
        {
            return await read();
        }
        catch (Statistics.Client.ApiException e) when (e.StatusCode == StatusCodes.Status409Conflict)
        {
            throw new ChallengeSourceException(ChallengeProblems.LapsNeedCorrection, e);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ChallengeSourceException(ChallengeProblems.StatisticsUnavailable, e);
        }
    }
}

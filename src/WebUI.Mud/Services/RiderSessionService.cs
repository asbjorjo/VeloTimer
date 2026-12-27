using System.Globalization;
using System.Net;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Calls the Statistics rider session API with the signed-in user's token and maps its wire types: the <c>/me</c>
/// operations for the rider themself, the <c>/riders/{riderId}</c> operations for a coached rider. Statistics decides
/// who may read a rider (403 otherwise).
/// </summary>
public sealed class RiderSessionService(IStatisticsClient statistics) : IRiderSessionService
{
    public Task<Contracts.RiderSessionsPageDTO> ListAsync(Guid? riderId, Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize,
        CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var page = riderId is { } rider
                ? await statistics.ListRiderRidingSessionsAsync(rider, facilityId, from, to, offset, pageSize, cancellationToken)
                : await statistics.ListOwnRidingSessionsAsync(facilityId, from, to, offset, pageSize, cancellationToken);
            return new Contracts.RiderSessionsPageDTO(page.Sessions.Select(Map).ToList(), page.NextOffset);
        });

    public async Task<Contracts.RiderSessionDetailDTO?> GetAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            return await AdministrationClientCall.Execute(async () =>
            {
                var detail = riderId is { } rider
                    ? await statistics.GetRiderRidingSessionAsync(rider, id, cancellationToken)
                    : await statistics.GetOwnRidingSessionAsync(id, cancellationToken);
                return new Contracts.RiderSessionDetailDTO(Map(detail.Session), detail.Bests.Select(best =>
                    new Contracts.RiderSessionItemBestDTO(best.StatisticsItemId, best.Name, best.ItemDistanceMetres, best.BestEntryId,
                        OptionalDuration(best.BestDuration), best.BestSpeed, best.BestTimeEnd, best.ValidCount, best.TotalCount,
                        best.IsPersonalBest, best.PreviousSessionId, best.PreviousSessionStart, OptionalDuration(best.PreviousBestDuration),
                        best.BestDernyPaced, best.IsLap, (Contracts.LeaderboardExclusionKind?)best.BestLeaderboardExclusion)).ToList())
                {
                    // Older Statistics servers omit the periods.
                    LeaderboardExclusions = (detail.LeaderboardExclusions ?? []).Select(period => new Contracts.SessionLeaderboardExclusionDTO(
                        (Contracts.LeaderboardExclusionKind)period.Kind, period.Reason, period.StartsAtUtc, period.EndsAtUtc)).ToList()
                };
            });
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<Contracts.RiderSessionEntryDTO>> GetEntriesAsync(Guid? riderId, Guid id, Guid? statisticsItemId,
        CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute<IReadOnlyList<Contracts.RiderSessionEntryDTO>>(async () =>
            (riderId is { } rider
                ? await statistics.ListRiderRidingSessionEntriesAsync(rider, id, statisticsItemId, cancellationToken)
                : await statistics.ListOwnRidingSessionEntriesAsync(id, statisticsItemId, cancellationToken)).Select(Map).ToList());

    public Task<IReadOnlyList<Contracts.RiderSessionEntryDTO>> GetPartsAsync(Guid? riderId, Guid id, Guid entryId,
        CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute<IReadOnlyList<Contracts.RiderSessionEntryDTO>>(async () =>
            (riderId is { } rider
                ? await statistics.ListRiderRidingSessionEntryPartsAsync(rider, id, entryId, cancellationToken)
                : await statistics.ListOwnRidingSessionEntryPartsAsync(id, entryId, cancellationToken)).Select(Map).ToList());

    private static Contracts.RiderSessionEntryDTO Map(RiderSessionEntryDTO entry) =>
        new(entry.Id, entry.StatisticsItemId, entry.TimeStart, entry.TimeEnd, Duration(entry.Duration),
            entry.Speed, entry.DistanceMetres, entry.IsValid, (Contracts.StatisticsEntryInvalidReason?)entry.InvalidReason,
            entry.DernyPaced, (Contracts.LeaderboardExclusionKind?)entry.LeaderboardExclusion) { Intermediates = Map(entry.Intermediates), Breakdown = Map(entry.Breakdown), PartCount = entry.PartCount };

    public Task<Contracts.RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default) =>
        SamplesAsync(riderId, id, null, null, cancellationToken);

    public Task<Contracts.RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken = default) =>
        SamplesAsync(riderId, id, from, to, cancellationToken);

    public Task<Contracts.RiderSessionSetsDTO> GetSetsAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var sets = riderId is { } rider
                ? await statistics.ListRiderRidingSessionSetsAsync(rider, id, cancellationToken)
                : await statistics.ListOwnRidingSessionSetsAsync(id, cancellationToken);
            return new Contracts.RiderSessionSetsDTO(
                sets.Sets.Select(set => new Contracts.RiderSessionSetDTO(set.Number, set.Start, set.End, set.DistanceMetres, set.MaxSpeed,
                    OptionalDuration(set.BreakBefore), set.SampleCount,
                    set.Speed.Select(point => new Contracts.RiderSessionSpeedPointDTO(point.Time, point.Speed)).ToList())).ToList(),
                sets.Flying.Select(flying => new Contracts.RiderFlyingEffortDTO(flying.TargetMetres, Duration(flying.Time), flying.SpeedMetresPerSecond)).ToList(),
                sets.Truncated);
        });

    private Task<Contracts.RiderSessionSamplesDTO> SamplesAsync(Guid? riderId, Guid id, DateTimeOffset? from, DateTimeOffset? to,
        CancellationToken cancellationToken) =>
        AdministrationClientCall.Execute(async () =>
        {
            var samples = riderId is { } rider
                ? await statistics.ListRiderRidingSessionSamplesAsync(rider, id, from, to, cancellationToken)
                : await statistics.ListOwnRidingSessionSamplesAsync(id, from, to, cancellationToken);
            return new Contracts.RiderSessionSamplesDTO(samples.Samples.Select(sample => new Contracts.RiderSessionSampleDTO(
                sample.TimeStart, sample.TimeEnd, Duration(sample.Duration), sample.DistanceMetres, sample.Speed,
                sample.ClosedLoopDistanceMetres, sample.CourseLayoutId, sample.CoursePointStartId, sample.CoursePointEndId)).ToList(), samples.Truncated);
        });

    public Task<Contracts.RiderItemTrendDTO> GetTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var trend = riderId is { } rider
                ? await statistics.GetRiderItemSessionTrendAsync(rider, statisticsItemId, limit, from, to, cancellationToken)
                : await statistics.GetOwnItemSessionTrendAsync(statisticsItemId, limit, from, to, cancellationToken);
            return new Contracts.RiderItemTrendDTO(trend.StatisticsItemId, trend.Sessions.Select(point =>
                new Contracts.RiderSessionBestPointDTO(point.SessionId, point.TimeStart, Duration(point.BestDuration), point.BestSpeed)).ToList());
        });

    public Task<Contracts.RiderDropOffTrendDTO> GetDropOffTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, double? maxSeconds, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var trend = riderId is { } rider
                ? await statistics.GetRiderItemDropOffTrendAsync(rider, statisticsItemId, limit, maxSeconds, from, to, cancellationToken)
                : await statistics.GetOwnItemDropOffTrendAsync(statisticsItemId, limit, maxSeconds, from, to, cancellationToken);
            return new Contracts.RiderDropOffTrendDTO(trend.StatisticsItemId, trend.Sessions.Select(point =>
                new Contracts.RiderSessionDropOffPointDTO(point.SessionId, point.TimeStart, point.Efforts, point.MedianDropOff,
                    point.FastestDropOff, OptionalDuration(point.FastestDuration), point.MedianEntrySpeed)).ToList());
        });

    public Task<IReadOnlyList<Guid>> GetSelectedItemsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute<IReadOnlyList<Guid>>(async () =>
            (riderId is { } rider
                ? await statistics.GetRiderSessionItemsAsync(rider, cancellationToken)
                : await statistics.GetOwnSessionItemsAsync(cancellationToken)).StatisticsItemIds.ToList());

    public Task<IReadOnlyList<Guid>> SaveSelectedItemsAsync(IReadOnlyList<Guid> statisticsItemIds, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute<IReadOnlyList<Guid>>(async () =>
            (await statistics.SaveOwnSessionItemsAsync(new RiderSessionItemsDTO { StatisticsItemIds = statisticsItemIds.ToList() },
                cancellationToken)).StatisticsItemIds.ToList());

    public async Task<Contracts.RiderProfileDTO?> GetRiderProfileAsync(Guid riderId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await AdministrationClientCall.Execute(async () =>
            {
                var profile = await statistics.GetRiderProfileAsync(riderId, cancellationToken);
                return new Contracts.RiderProfileDTO(profile.UserId, profile.ProfileName, profile.IsPublic);
            });
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<Contracts.RiderPersonalBestsDTO> GetPersonalBestsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var bests = riderId is { } rider
                ? await statistics.GetRiderPersonalBestsAsync(rider, cancellationToken)
                : await statistics.GetOwnPersonalBestsAsync(cancellationToken);
            return new Contracts.RiderPersonalBestsDTO(bests.Bests.Select(best => new Contracts.RiderPersonalBestDTO(
                best.StatisticsItemId, best.Name, best.ItemDistanceMetres, best.RankBySpeed, best.ValidCount, Map(best.Best))).ToList(),
                bests.LapCount, bests.LapDistanceMetres);
        });

    public Task<Contracts.RiderItemTopResultsDTO> GetTopResultsAsync(Guid? riderId, Guid statisticsItemId, int limit,
        CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var top = riderId is { } rider
                ? await statistics.GetRiderItemTopResultsAsync(rider, statisticsItemId, limit, cancellationToken)
                : await statistics.GetOwnItemTopResultsAsync(statisticsItemId, limit, cancellationToken);
            return new Contracts.RiderItemTopResultsDTO(top.StatisticsItemId, top.RankBySpeed, top.Results.Select(Map).ToList());
        });

    public Task<Contracts.RiderActivitySeriesDTO> GetActivityAsync(Guid? riderId, DateTimeOffset from, DateTimeOffset? to, string bucket,
        string timeZone, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var series = riderId is { } rider
                ? await statistics.GetRiderActivityAsync(rider, from, to, bucket, timeZone, cancellationToken)
                : await statistics.GetOwnActivityAsync(from, to, bucket, timeZone, cancellationToken);
            return new Contracts.RiderActivitySeriesDTO(series.Bucket, series.TimeZone, series.Buckets.Select(b =>
                new Contracts.RiderActivityBucketDTO(b.Start, b.End, b.Sessions, b.DistanceMetres, Duration(b.MovingTime), Duration(b.TimeOnTrack))).ToList());
        });

    private static Contracts.RiderPersonalResultDTO Map(RiderPersonalResultDTO result) => new(
        result.EntryId, result.SessionId, result.FacilityId, result.TimeEnd, Duration(result.Duration), result.Speed, result.DistanceMetres,
        result.DernyPaced, (Contracts.LeaderboardExclusionKind?)result.LeaderboardExclusion) { Intermediates = Map(result.Intermediates) };

    // Older Statistics servers omit intermediates.
    private static IReadOnlyList<Contracts.StatisticsIntermediateTimeDTO> Map(ICollection<StatisticsIntermediateTimeDTO>? intermediates) =>
        intermediates is null ? [] : intermediates.Select(intermediate => new Contracts.StatisticsIntermediateTimeDTO(
            intermediate.CoursePointId, intermediate.DistanceMetres, Duration(intermediate.Elapsed))).ToList();

    // Null unless the result's configuration has the sprint breakdown switched on (older servers omit it).
    private static Contracts.StatisticsSprintBreakdownDTO? Map(StatisticsSprintBreakdownDTO? breakdown) =>
        breakdown is null ? null : new(Map(breakdown.LeadIn), Map(breakdown.Entry),
            (breakdown.Segments ?? []).Select(segment => Map(segment)!).ToList(), Map(breakdown.FirstPart), Map(breakdown.FinalPart),
            breakdown.DropOff, OptionalDifference(breakdown.DropOffTime));

    private static Contracts.StatisticsSprintSegmentDTO? Map(StatisticsSprintSegmentDTO? segment) =>
        segment is null ? null : new(segment.FromCoursePointId, segment.ToCoursePointId, segment.DistanceMetres, Duration(segment.Duration), segment.Speed);

    private static Contracts.RiderSessionSummaryDTO Map(RiderSessionSummaryDTO session) => new(
        session.Id, session.FacilityId, session.TimeStart, session.TimeEnd, Duration(session.TimeOnTrack), Duration(session.MovingTime),
        session.DistanceMetres, session.AverageSpeed, session.MaxSpeed, session.ValidEntryCount,
        session.Items.Select(item => new Contracts.RiderSessionItemDTO(item.StatisticsItemId, item.Name, item.IsLap)).ToList(),
        string.IsNullOrEmpty(session.Sport) ? "TrackCycling" : session.Sport, session.ClosesAt);

    // NSwag carries TimeSpan as the invariant "c" string; zero is valid here (a session of one passing).
    internal static TimeSpan Duration(string? value) =>
        TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var duration) && duration >= TimeSpan.Zero
            ? duration : throw new InvalidDataException("A session duration was missing or invalid.");

    private static TimeSpan? OptionalDuration(string? value) => value is null ? null : Duration(value);

    /// <summary>A time difference, negative when the later part was faster (the sprint drop-off time).</summary>
    private static TimeSpan? OptionalDifference(string? value) =>
        value is null ? null
        : TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var difference) ? difference
        : throw new InvalidDataException("A time difference was invalid.");
}

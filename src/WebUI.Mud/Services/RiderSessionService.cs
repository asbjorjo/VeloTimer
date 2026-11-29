using System.Globalization;
using System.Net;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Calls the Statistics rider session API with the signed-in user's token and maps its wire types.</summary>
public sealed class RiderSessionService(IStatisticsClient statistics) : IRiderSessionService
{
    public Task<Contracts.RiderSessionsPageDTO> ListAsync(Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize,
        CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var page = await statistics.ListOwnRidingSessionsAsync(facilityId, from, to, offset, pageSize, cancellationToken);
            return new Contracts.RiderSessionsPageDTO(page.Sessions.Select(Map).ToList(), page.NextOffset);
        });

    public async Task<Contracts.RiderSessionDetailDTO?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            return await AdministrationClientCall.Execute(async () =>
            {
                var detail = await statistics.GetOwnRidingSessionAsync(id, cancellationToken);
                return new Contracts.RiderSessionDetailDTO(Map(detail.Session), detail.Bests.Select(best =>
                    new Contracts.RiderSessionItemBestDTO(best.StatisticsItemId, best.Name, best.ItemDistanceMetres, best.BestEntryId,
                        OptionalDuration(best.BestDuration), best.BestSpeed, best.BestTimeEnd, best.ValidCount, best.TotalCount,
                        best.IsPersonalBest, best.PreviousSessionId, best.PreviousSessionStart, OptionalDuration(best.PreviousBestDuration))).ToList());
            });
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<Contracts.RiderSessionEntryDTO>> GetEntriesAsync(Guid id, Guid? statisticsItemId,
        CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute<IReadOnlyList<Contracts.RiderSessionEntryDTO>>(async () =>
            (await statistics.ListOwnRidingSessionEntriesAsync(id, statisticsItemId, cancellationToken)).Select(entry =>
                new Contracts.RiderSessionEntryDTO(entry.Id, entry.StatisticsItemId, entry.TimeStart, entry.TimeEnd, Duration(entry.Duration),
                    entry.Speed, entry.DistanceMetres, entry.IsValid, (Contracts.StatisticsEntryInvalidReason?)entry.InvalidReason)).ToList());

    public Task<Contracts.RiderSessionSamplesDTO> GetSamplesAsync(Guid id, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var samples = await statistics.ListOwnRidingSessionSamplesAsync(id, cancellationToken);
            return new Contracts.RiderSessionSamplesDTO(samples.Samples.Select(sample => new Contracts.RiderSessionSampleDTO(
                sample.TimeStart, sample.TimeEnd, Duration(sample.Duration), sample.DistanceMetres, sample.Speed)).ToList(), samples.Truncated);
        });

    public Task<Contracts.RiderItemTrendDTO> GetTrendAsync(Guid statisticsItemId, int limit, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var trend = await statistics.GetOwnItemSessionTrendAsync(statisticsItemId, limit, cancellationToken);
            return new Contracts.RiderItemTrendDTO(trend.StatisticsItemId, trend.Sessions.Select(point =>
                new Contracts.RiderSessionBestPointDTO(point.SessionId, point.TimeStart, Duration(point.BestDuration), point.BestSpeed)).ToList());
        });

    public Task<IReadOnlyList<Guid>> GetSelectedItemsAsync(CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute<IReadOnlyList<Guid>>(async () =>
            (await statistics.GetOwnSessionItemsAsync(cancellationToken)).StatisticsItemIds.ToList());

    public Task<IReadOnlyList<Guid>> SaveSelectedItemsAsync(IReadOnlyList<Guid> statisticsItemIds, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute<IReadOnlyList<Guid>>(async () =>
            (await statistics.SaveOwnSessionItemsAsync(new RiderSessionItemsDTO { StatisticsItemIds = statisticsItemIds.ToList() },
                cancellationToken)).StatisticsItemIds.ToList());

    private static Contracts.RiderSessionSummaryDTO Map(RiderSessionSummaryDTO session) => new(
        session.Id, session.FacilityId, session.TimeStart, session.TimeEnd, Duration(session.TimeOnTrack), Duration(session.MovingTime),
        session.DistanceMetres, session.AverageSpeed, session.MaxSpeed, session.ValidEntryCount,
        session.Items.Select(item => new Contracts.RiderSessionItemDTO(item.StatisticsItemId, item.Name)).ToList());

    // NSwag carries TimeSpan as the invariant "c" string; zero is valid here (a session of one passing).
    internal static TimeSpan Duration(string? value) =>
        TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var duration) && duration >= TimeSpan.Zero
            ? duration : throw new InvalidDataException("A session duration was missing or invalid.");

    private static TimeSpan? OptionalDuration(string? value) => value is null ? null : Duration(value);
}

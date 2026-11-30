using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public interface IStatisticsService
{
    Task<HallOfFameView> GetHallOfFameAsync(HallOfFameRequest request, CancellationToken cancellationToken = default);

    Task<PublicStatisticsDiscoveryDTO> GetPublicDiscoveryAsync(CancellationToken cancellationToken = default);

    Task<PublicStatisticsResultsPageDTO> GetPublicResultsAsync(GetPublicStatisticsResultsRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BestStatisticsResultView>> GetBestResultsAsync(Guid? facilityId = null, DateTimeOffset? from = null,
        DateTimeOffset? to = null, CancellationToken cancellationToken = default);

    /// <summary>Public riding activity from <paramref name="from"/> to <paramref name="to"/> (default now), optionally at one facility.</summary>
    Task<ActivitySummaryDTO> GetActivityAsync(DateTimeOffset from, DateTimeOffset? to = null, Guid? facilityId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Public riders' default-lap counts and distance in the request's window, ranked by its measure; a null
    /// facility counts every facility.
    /// </summary>
    Task<PublicLapTotalsDTO> GetLapTotalsAsync(PublicLapTotalsRequest request, CancellationToken cancellationToken = default);
}

using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public interface IStatisticsService
{
    Task<HallOfFameView> GetHallOfFameAsync(HallOfFameRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The Hall of Fame categories of a sport (the facility's current sport, else track cycling, when null), in tab order.
    /// Hosts without the Statistics API keep today's track cycling tabs.
    /// </summary>
    Task<HallOfFameCategoriesDTO> GetHallOfFameCategoriesAsync(Guid? facilityId, string? sport = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new HallOfFameCategoriesDTO("TrackCycling", HallOfFameQuery.Categories));

    Task<PublicStatisticsDiscoveryDTO> GetPublicDiscoveryAsync(CancellationToken cancellationToken = default);

    Task<PublicStatisticsResultsPageDTO> GetPublicResultsAsync(GetPublicStatisticsResultsRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>The fastest public result per item; without a facility, <paramref name="sport"/> keeps the facilities in it.</summary>
    Task<IReadOnlyList<BestStatisticsResultView>> GetBestResultsAsync(Guid? facilityId = null, DateTimeOffset? from = null,
        DateTimeOffset? to = null, CancellationToken cancellationToken = default, string? sport = null);

    /// <summary>Public riding activity from <paramref name="from"/> to <paramref name="to"/> (default now), optionally at one facility.</summary>
    /// Without a facility, <paramref name="sport"/> counts only sessions in that sport.
    Task<ActivitySummaryDTO> GetActivityAsync(DateTimeOffset from, DateTimeOffset? to = null, Guid? facilityId = null,
        CancellationToken cancellationToken = default, string? sport = null);

    /// <summary>
    /// Public riders' default-lap counts and distance in the request's window, ranked by its measure; a null
    /// facility counts every facility.
    /// </summary>
    Task<PublicLapTotalsDTO> GetLapTotalsAsync(PublicLapTotalsRequest request, CancellationToken cancellationToken = default);
}

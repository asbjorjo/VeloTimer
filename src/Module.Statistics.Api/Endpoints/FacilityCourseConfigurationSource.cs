using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// The API's configuration source: facility course histories only, for resolving each facility's lap. Installation
/// histories belong to the recompute, which reads them from Timing.
/// </summary>
internal sealed class FacilityCourseConfigurationSource(IFacilitiesClient facilities) : IStatisticsConfigurationSource
{
    public Task<InstallationFacilityHistory> GetInstallationAsync(Guid installationId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The Statistics API reads facility course histories only.");

    public Task<FacilityCourseHistory> GetFacilityCourseAsync(Guid facilityId, CancellationToken cancellationToken) =>
        FacilityCourseHistorySource.ReadAsync(facilities, facilityId, cancellationToken);
}

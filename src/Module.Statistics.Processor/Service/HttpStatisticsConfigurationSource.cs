using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Timing.Client;

namespace VeloTime.Module.Statistics.Service;

/// <summary>
/// Reads configuration history from Facilities and Timing over HTTP, one call per scope. Used only on a
/// cache miss (<see cref="StatisticsConfigurationHistory"/>).
/// </summary>
public sealed class HttpStatisticsConfigurationSource(ITimingClient timing, IFacilitiesClient facilities) : IStatisticsConfigurationSource
{
    public async Task<InstallationFacilityHistory> GetInstallationAsync(Guid installationId, CancellationToken cancellationToken)
    {
        try
        {
            var assignments = await timing.GetInstallationFacilityAssignmentsAsync(installationId, cancellationToken);
            return new()
            {
                InstallationId = installationId,
                Assignments = assignments.Select(assignment => new InstallationFacilityVersion
                {
                    FacilityId = assignment.FacilityId,
                    ValidFromUtc = Utc(assignment.ValidFromUtc),
                    ValidToUtc = Utc(assignment.ValidToUtc)
                }).ToList()
            };
        }
        catch (Timing.Client.ApiException exception) when (exception.StatusCode == 404)
        {
            return new() { InstallationId = installationId };
        }
    }

    public Task<FacilityCourseHistory> GetFacilityCourseAsync(Guid facilityId, CancellationToken cancellationToken) =>
        FacilityCourseHistorySource.ReadAsync(facilities, facilityId, cancellationToken);

    private static DateTime? Utc(DateTimeOffset? value) => value?.UtcDateTime;
    private static DateTime? Utc(DateTime? value) =>
        value is { } time ? DateTime.SpecifyKind(time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : time, DateTimeKind.Utc) : null;
}

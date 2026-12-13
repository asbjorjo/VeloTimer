using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Loop health reads for Timing admins. Times are UTC; the UI converts them for display.</summary>
public interface ILoopHealthAdministrationService
{
    /// <param name="facilityId">Narrows to installations at one facility; null lists every permitted installation.</param>
    Task<Timing.LoopHealthOverview> GetOverviewAsync(CancellationToken cancellationToken = default, Guid? facilityId = null);

    Task<Timing.LoopHealthSeries> GetSeriesAsync(Guid installationId, DateTimeOffset fromUtc, DateTimeOffset toUtc, string bucket,
        IReadOnlyCollection<Guid> timingPointIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Timing.LoopHealthTransponder>> GetTranspondersAsync(Guid installationId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);
}

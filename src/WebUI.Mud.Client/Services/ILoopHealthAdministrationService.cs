using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Loop health reads for Timing admins. Times are UTC; the UI converts them for display.</summary>
public interface ILoopHealthAdministrationService
{
    Task<Timing.LoopHealthOverview> GetOverviewAsync(CancellationToken cancellationToken = default);

    Task<Timing.LoopHealthSeries> GetSeriesAsync(Guid installationId, DateTimeOffset fromUtc, DateTimeOffset toUtc, string bucket,
        IReadOnlyCollection<Guid> timingPointIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Timing.LoopHealthTransponder>> GetTranspondersAsync(Guid installationId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);
}

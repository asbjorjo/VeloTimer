using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Service;

/// <summary>A rider's session as Export needs it to build and describe an activity.</summary>
/// <param name="Device">The session's device data (api/export-contract.md "Device data"); null when none was read.</param>
/// <param name="Conditions">The conditions during the session (api/export-contract.md "Conditions"); null when there are none.</param>
/// <param name="ConditionsUnread">The conditions could not be read, so <paramref name="Conditions"/> says nothing.</param>
public sealed record ExportSessionData(RiderSessionDetailDTO Detail, RiderSessionSamplesDTO Samples, string? FacilityName, ExportCourse Course,
    SessionDeviceDataDTO? Device = null, RiderSessionConditionsDTO? Conditions = null,
    bool ConditionsUnread = false);

/// <summary>
/// Reads a rider's own session without the rider present (docs/session-export-plan.md, phase 3): the Export API reads
/// Statistics with its own service client.
/// </summary>
public interface IExportSessionSource
{
    /// <summary>The session, or null when it is gone, not the rider's, or at a facility the rider can't see. Other
    /// failures throw, and the caller tries again later.</summary>
    /// <param name="lastAttempt">The caller won't try again: a failed conditions read then gives
    /// <see cref="ExportSessionData.ConditionsUnread"/> instead of throwing.</param>
    Task<ExportSessionData?> GetAsync(Guid riderId, Guid sessionId, bool lastAttempt, CancellationToken cancellationToken);
}

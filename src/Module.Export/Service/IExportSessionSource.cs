using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Service;

/// <summary>A rider's session as Export needs it to build and describe an activity.</summary>
public sealed record ExportSessionData(RiderSessionDetailDTO Detail, RiderSessionSamplesDTO Samples, string? FacilityName, ExportCourse Course);

/// <summary>
/// Reads a rider's own session without the rider present (docs/session-export-plan.md, phase 3): the Export API reads
/// Statistics with its own service client.
/// </summary>
public interface IExportSessionSource
{
    /// <summary>The session, or null when it is gone, not the rider's, or at a facility the rider can't see. Other
    /// failures throw, and the caller tries again later.</summary>
    Task<ExportSessionData?> GetAsync(Guid riderId, Guid sessionId, CancellationToken cancellationToken);
}

using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Reads a session's device data for an activity file or a manual Strava send (api/export-contract.md "Device data"),
/// with the signed-in user's token: the own session, or a coached rider's. Device data is extra: when it can't be read
/// the file is built without it (and so is the content hash, matching the file), rather than the download or send
/// failing.
/// </summary>
internal static class ExportDeviceData
{
    public static async Task<Contracts.SessionDeviceDataDTO?> ReadAsync(IDeviceRecordingService? devices, Guid? riderId, Guid sessionId,
        ILogger logger, CancellationToken cancellationToken)
    {
        if (devices is null) return null;
        try
        {
            var data = await devices.GetAsync(riderId, sessionId, cancellationToken);
            return data is { Recordings.Count: > 0 } ? data : null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Device data for session {SessionId} could not be read; exporting it without device data", sessionId);
            return null;
        }
    }
}

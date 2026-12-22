using System.Net;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Reads a session's device data for an activity file or a manual Strava send (api/export-contract.md "Device data"),
/// with the signed-in user's token: the own session, or a coached rider's. No recordings is null, so the file and its
/// content hash are the session's alone.
/// </summary>
internal static class ExportDeviceData
{
    /// <summary>The code of the retryable failure a manual send answers when the device data can't be read.</summary>
    public const string UnavailableCode = "device_data_unavailable";

    /// <summary>For a download: when the device data can't be read the file is built without it (and says nothing about
    /// a device), rather than the download failing.</summary>
    public static async Task<Contracts.SessionDeviceDataDTO?> ReadAsync(IDeviceRecordingService? devices, Guid? riderId, Guid sessionId,
        ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadOrThrowAsync(devices, riderId, sessionId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Device data for session {SessionId} could not be read; exporting it without device data", sessionId);
            return null;
        }
    }

    /// <summary>
    /// For a manual Strava send: Strava can't replace an activity's data, so a send never falls back to the timing-only
    /// file. A read failure is a retryable <see cref="ExportFailure"/> (<see cref="UnavailableCode"/>), thrown before
    /// anything is queued.
    /// </summary>
    public static async Task<Contracts.SessionDeviceDataDTO?> ReadForSendAsync(IDeviceRecordingService? devices, Guid sessionId,
        ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadOrThrowAsync(devices, null, sessionId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Device data for session {SessionId} could not be read; not sending it", sessionId);
            throw new ExportFailure(HttpStatusCode.ServiceUnavailable, UnavailableCode,
                "The session's device data could not be read. Try again.");
        }
    }

    private static async Task<Contracts.SessionDeviceDataDTO?> ReadOrThrowAsync(IDeviceRecordingService? devices, Guid? riderId,
        Guid sessionId, CancellationToken cancellationToken)
    {
        if (devices is null) return null;
        var data = await devices.GetAsync(riderId, sessionId, cancellationToken);
        return data is { Recordings.Count: > 0 } ? data : null;
    }
}

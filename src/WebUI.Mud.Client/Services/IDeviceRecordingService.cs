using System.Net;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// A rider's device recordings (FIT files from a head unit or watch) lined up with a session's passings
/// (api/device-recording-contract.md). <c>riderId</c> null reads the signed-in rider's own session; a rider id reads a
/// coached rider's, read-only. Only the rider uploads and deletes. Quantities are SI units and times UTC.
/// </summary>
public interface IDeviceRecordingService
{
    /// <summary>The recordings overlapping the session, their samples pinned to the passings and the distance over the
    /// measuring line per set; empty lists when the rider uploaded none.</summary>
    Task<SessionDeviceDataDTO> GetAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>The rider's best average power per duration, and each session's own; empty lists without recorded power.</summary>
    Task<RiderPowerBestsDTO> GetPowerBestsAsync(Guid? riderId, CancellationToken cancellationToken = default);

    /// <summary>The session's stretches of steady speed and power with the drag area of each; empty without power. The rider's
    /// weight is only returned for their own session.</summary>
    Task<SessionSteadyEffortsDTO> GetSteadyEffortsAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Sets what the signed-in rider weighs with bike and kit (kg) from one of their sessions on; null removes every
    /// weight they entered.</summary>
    Task SaveTotalMassAsync(Guid sessionId, double? kilograms, CancellationToken cancellationToken = default);

    /// <summary>Uploads a FIT file for one of the signed-in rider's sessions. Throws <see cref="DeviceRecordingFailure"/>
    /// with the Statistics problem code when the file is unreadable, too large or does not overlap the session.</summary>
    Task<DeviceRecordingUpload> UploadAsync(Guid sessionId, Stream content, string fileName, string? contentType,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes one of the signed-in rider's recordings; false when it is unknown (already deleted).</summary>
    Task<bool> DeleteAsync(Guid recordingId, CancellationToken cancellationToken = default);
}

/// <summary>An uploaded recording; <see cref="AlreadyUploaded"/> when the same file was stored before.</summary>
public sealed record DeviceRecordingUpload(DeviceRecordingDTO Recording, bool AlreadyUploaded);

/// <summary>A device recording upload was refused; <see cref="Code"/> is the <see cref="DeviceRecordingProblems"/> code
/// when the Statistics API gave one.</summary>
public sealed class DeviceRecordingFailure(HttpStatusCode status, string? code, string message) : HttpRequestException(message, null, status)
{
    public string? Code { get; } = code;
}

/// <summary>Routes and limits shared by the BFF and its browser client.</summary>
public static class DeviceRecordingRoutes
{
    /// <summary>The largest FIT file accepted (10 MB), as in the Statistics API.</summary>
    public const long MaxFileBytes = 10 * 1024 * 1024;

    /// <summary>Room for the multipart boundaries and headers around the file.</summary>
    public const long MultipartOverhead = 64 * 1024;

    /// <summary>The multipart part that carries the file.</summary>
    public const string FilePart = "file";

    public static string DataUrl(Guid sessionId, Guid? riderId = null) => $"{RiderSessionRoutes.SessionsUrl(riderId)}/{sessionId:D}/device-data";

    public static string PowerBestsUrl(Guid? riderId) => $"{RiderSessionRoutes.Root(riderId)}/power-bests";

    public static string SteadyEffortsUrl(Guid sessionId, Guid? riderId = null) => $"{RiderSessionRoutes.SessionsUrl(riderId)}/{sessionId:D}/steady-efforts";

    public static string TotalMassUrl(Guid sessionId) => $"{RiderSessionRoutes.Sessions}/{sessionId:D}/total-mass";

    public static string UploadUrl(Guid sessionId) => $"{RiderSessionRoutes.Sessions}/{sessionId:D}/device-recordings";

    public static string DeleteUrl(Guid recordingId) => $"api/me/device-recordings/{recordingId:D}";

    /// <summary>The resource key of the message for a refused upload.</summary>
    public static string ErrorKey(HttpRequestException failure) => (failure as DeviceRecordingFailure)?.Code switch
    {
        DeviceRecordingProblems.Unreadable => "DeviceUploadUnreadable",
        DeviceRecordingProblems.NoOverlap => "DeviceUploadNoOverlap",
        DeviceRecordingProblems.TooLarge => "DeviceUploadTooLarge",
        DeviceRecordingProblems.TooMany => "DeviceUploadTooMany",
        _ => failure.StatusCode switch
        {
            HttpStatusCode.RequestEntityTooLarge => "DeviceUploadTooLarge",
            HttpStatusCode.NotFound => "SessionNotFound",
            HttpStatusCode.Unauthorized => "SignInRequired",
            HttpStatusCode.Forbidden => "NoPermission",
            _ => "DeviceUploadFailed"
        }
    };
}

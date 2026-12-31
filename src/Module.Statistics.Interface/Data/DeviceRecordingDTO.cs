namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>Where a device recording came from (api/device-recording-contract.md).</summary>
public static class DeviceRecordingSources
{
    /// <summary>A FIT file the rider uploaded.</summary>
    public const string Upload = "upload";
    /// <summary>Imported from Garmin Connect (later).</summary>
    public const string Garmin = "garmin";
}

/// <summary>Problem codes (the <c>code</c> extension) of the device recording routes.</summary>
public static class DeviceRecordingProblems
{
    /// <summary>The file is not a FIT activity with record messages, nor a ZIP holding exactly one <c>.fit</c> file.</summary>
    public const string Unreadable = "device-recording.unreadable";
    /// <summary>The file has no records during the session.</summary>
    public const string NoOverlap = "device-recording.no-overlap";
    /// <summary>The file, or the FIT file inside a ZIP, is over the size limit.</summary>
    public const string TooLarge = "device-recording.too-large";
    /// <summary>A session already has the most device recordings overlapping it.</summary>
    public const string TooMany = "device-recording.too-many";
}

/// <summary>
/// A rider's device recording (the stored part of an uploaded FIT file). Times are UTC with offsets.
/// </summary>
/// <param name="Id">The recording identifier.</param>
/// <param name="Source"><see cref="DeviceRecordingSources"/>: <c>upload</c>, later <c>garmin</c>.</param>
/// <param name="DeviceName">Manufacturer and product from the file, e.g. "Garmin Fenix 8"; null when the file names none.</param>
/// <param name="TimeStart">The first stored sample, on the device's clock.</param>
/// <param name="TimeEnd">The last stored sample, on the device's clock.</param>
/// <param name="UploadedAt">When the recording was stored.</param>
/// <param name="SpeedAvailable">The device distance lined up with the session's passings, so the pinned distance and
/// speed are shown; otherwise only heart rate, power and cadence are.</param>
public sealed record DeviceRecordingDTO(
    Guid Id,
    string Source,
    string? DeviceName,
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    DateTimeOffset UploadedAt,
    bool SpeedAvailable);

/// <summary>
/// The device data of a riding session: the recordings overlapping it, their samples on the session's timeline and the
/// distance ridden over the measuring line per set. Empty arrays when there is no recording.
/// </summary>
/// <param name="Recordings">Recordings overlapping the session.</param>
/// <param name="Samples">Samples inside the session window in time order; where recordings overlap, the latest upload wins.</param>
/// <param name="Sets">The session's sets (as <c>/sets</c>).</param>
/// <param name="PowerBests">The best average power per duration in the session, shortest first; empty (null from a release
/// before it) without power.</param>
public sealed record SessionDeviceDataDTO(
    IReadOnlyList<DeviceRecordingDTO> Recordings,
    IReadOnlyList<DeviceSampleDTO> Samples,
    IReadOnlyList<DeviceSetDTO> Sets,
    IReadOnlyList<DevicePowerBestDTO>? PowerBests = null);

/// <summary>
/// One device sample on the session's timeline: the device's whole second shifted by the clock offset found against the
/// passings (so not a whole second of UTC). Distance and speed are pinned to the passings and null in pauses or when the
/// recording's speed was not accepted; heart rate, power, cadence and temperature are the device's.
/// </summary>
/// <param name="Time">The sample time on the session's clock.</param>
/// <param name="DistanceMetres">Session distance from its first passing, in metres.</param>
/// <param name="Speed">Metres per second, the derivative of the pinned distance.</param>
/// <param name="HeartRate">Beats per minute.</param>
/// <param name="Power">Watts.</param>
/// <param name="Cadence">Revolutions per minute.</param>
/// <param name="Temperature">The temperature the device measured, in kelvin.</param>
public sealed record DeviceSampleDTO(
    DateTimeOffset Time,
    double? DistanceMetres,
    double? Speed,
    int? HeartRate,
    int? Power,
    int? Cadence,
    double? Temperature = null);

/// <summary>
/// One set of the session (riding between track exits, as <c>/sets</c>) with the distance ridden over the measuring line.
/// </summary>
/// <param name="Start">The set's first passing.</param>
/// <param name="End">The set's last passing.</param>
/// <param name="ExtraDistanceRatio">How much further than the measuring line the set was ridden, against the session's
/// rolling laps (0.013 = 1.3 % further; negative = shorter). Null when speed was not accepted or the set has fewer than 2 laps.</param>
/// <param name="DevelopmentMetres">The gear ridden: metres forward per turn of the cranks on a fixed gear. Null when speed
/// was not accepted, without cadence, or when it is not one steady gear.</param>
public sealed record DeviceSetDTO(DateTimeOffset Start, DateTimeOffset End, double? ExtraDistanceRatio, double? DevelopmentMetres = null);

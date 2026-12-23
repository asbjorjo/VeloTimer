namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A rider's own device recording (a FIT file from a head unit or watch, api/device-recording-contract.md). It belongs
/// to the rider, not to a riding session: session IDs change when a recompute merges or splits sessions, so a recording
/// is found by time overlap. Only the part of the file overlapping the rider's sessions (±10 minutes) is stored, as
/// <see cref="DeviceSample"/> rows; the file itself is not kept. Calibration runs on read; only
/// the power bests per session are stored (<see cref="SessionPower"/>).
/// </summary>
public class DeviceRecording
{
    public Guid Id { get; init; }
    /// <summary>The rider (<see cref="StatsProfile.UserId"/>, no foreign key: a rider may upload before a profile row exists).</summary>
    public Guid UserId { get; init; }
    /// <summary>Where the recording came from: <see cref="Interface.Data.DeviceRecordingSources"/>.</summary>
    public string Source { get; init; } = Interface.Data.DeviceRecordingSources.Upload;
    /// <summary>Manufacturer and product from the FIT <c>file_id</c>/<c>device_info</c>, e.g. "Garmin Fenix 8".</summary>
    public string? DeviceName { get; init; }
    /// <summary>The first stored sample (UTC).</summary>
    public DateTime TimeStart { get; set; }
    /// <summary>The last stored sample (UTC).</summary>
    public DateTime TimeEnd { get; set; }
    public DateTime UploadedAt { get; init; }
    /// <summary>Lowercase hex SHA-256 of the uploaded file; one recording per rider and file.</summary>
    public string ContentHash { get; init; } = "";
    public List<DeviceSample> Samples { get; init; } = [];
}

/// <summary>One recorded second of a <see cref="DeviceRecording"/>, on the device's clock. Quantities in SI units.</summary>
public class DeviceSample
{
    public Guid RecordingId { get; init; }
    /// <summary>The device timestamp (UTC, whole seconds as recorded).</summary>
    public DateTime Time { get; init; }
    /// <summary>The device's cumulative (wheel) distance in metres.</summary>
    public double? DistanceMetres { get; init; }
    /// <summary>The device's speed in metres per second.</summary>
    public double? Speed { get; init; }
    /// <summary>Beats per minute.</summary>
    public short? HeartRate { get; init; }
    /// <summary>Watts.</summary>
    public int? Power { get; init; }
    /// <summary>Revolutions per minute.</summary>
    public short? Cadence { get; init; }
}

using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>Device recordings for page tests: none unless a test adds some.</summary>
public sealed class FakeDeviceRecordingService : IDeviceRecordingService
{
    public Dictionary<Guid, SessionDeviceDataDTO> Sessions { get; } = [];
    public List<(Guid? Rider, Guid Id)> Calls { get; } = [];
    public List<Guid> Deleted { get; } = [];
    /// <summary>When set, every read fails with it.</summary>
    public Exception? ReadFailure { get; set; }
    /// <summary>When set, every upload fails with it; otherwise an upload returns <see cref="Uploaded"/>.</summary>
    public Exception? UploadFailure { get; set; }
    public DeviceRecordingUpload? Uploaded { get; set; }
    public List<(Guid SessionId, string FileName, long Bytes)> Uploads { get; } = [];

    public Task<SessionDeviceDataDTO> GetAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        lock (Calls) Calls.Add((riderId, sessionId));
        if (ReadFailure is { } failure) return Task.FromException<SessionDeviceDataDTO>(failure);
        return Task.FromResult(Sessions.GetValueOrDefault(sessionId) ?? new SessionDeviceDataDTO([], [], []));
    }

    /// <summary>What every power bests read returns; none unless a test sets it.</summary>
    public RiderPowerBestsDTO PowerBests { get; set; } = new([], [], false);

    public Task<RiderPowerBestsDTO> GetPowerBestsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
        ReadFailure is { } failure ? Task.FromException<RiderPowerBestsDTO>(failure) : Task.FromResult(PowerBests);

    /// <summary>What every steady efforts read returns; none unless a test sets it.</summary>
    public SessionSteadyEffortsDTO SteadyEfforts { get; set; } = new([], null, null, null, 0.0025, 0.98);
    /// <summary>When set, every steady efforts read fails with it.</summary>
    public Exception? SteadyFailure { get; set; }

    public Task<SessionSteadyEffortsDTO> GetSteadyEffortsAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default) =>
        SteadyFailure is { } failure ? Task.FromException<SessionSteadyEffortsDTO>(failure) : Task.FromResult(SteadyEfforts);

    public Task SaveTotalMassAsync(Guid sessionId, double? kilograms, CancellationToken cancellationToken = default)
    {
        SteadyEfforts = SteadyEfforts with { TotalMass = kilograms };
        return Task.CompletedTask;
    }

    public async Task<DeviceRecordingUpload> UploadAsync(Guid sessionId, Stream content, string fileName, string? contentType,
        CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        lock (Uploads) Uploads.Add((sessionId, fileName, buffer.Length));
        if (UploadFailure is { } failure) throw failure;
        return Uploaded ?? throw new InvalidOperationException("No upload result set.");
    }

    public Task<bool> DeleteAsync(Guid recordingId, CancellationToken cancellationToken = default)
    {
        lock (Deleted) Deleted.Add(recordingId);
        return Task.FromResult(true);
    }

    /// <summary>A recording over <paramref name="start"/>–<paramref name="end"/> with 1 Hz samples a little after whole
    /// seconds, heart rate, power and cadence, and one set with its distance over the measuring line.</summary>
    public static SessionDeviceDataDTO Sample(DateTimeOffset start, DateTimeOffset end, bool speed = true, double? extra = 0.013,
        string? device = "Garmin Fenix 8")
    {
        var seconds = (int)(end - start).TotalSeconds;
        var samples = Enumerable.Range(0, seconds + 1).Select(i => new DeviceSampleDTO(start.AddSeconds(i + 0.37), speed ? i * 12.5 : null,
            speed ? 12.5 + Math.Sin(i / 30.0) : null, 140 + i % 20, 250 + i % 50, 95)).ToList();
        return new SessionDeviceDataDTO(
            [new(Guid.Parse("de71ce00-0000-4000-8000-000000000001"), DeviceRecordingSources.Upload, device, start, end, start.AddDays(1), speed)],
            samples,
            [new(start, end, extra, speed ? 7.39 : null)],
            [new(TimeSpan.FromSeconds(1), 1104, start.AddMinutes(2)), new(TimeSpan.FromMinutes(5), 312.4, start.AddMinutes(6))]);
    }
}

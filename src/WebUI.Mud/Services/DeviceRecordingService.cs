using System.Net;
using System.Text.Json;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Calls the Statistics device recording routes (api/device-recording-contract.md) with the signed-in user's token:
/// uploads and deletes on <c>/me</c>, reads on <c>/me</c> or, for a coach, on <c>/riders/{riderId}</c>. Statistics decides
/// who may read a rider (403 otherwise) and refuses unreadable, too large or non-overlapping files with a problem code.
/// </summary>
public sealed class DeviceRecordingService(IStatisticsClient statistics, TimeProvider? clock = null) : IDeviceRecordingService
{
    /// <summary>A recording stored this long before the upload started is the same file uploaded before. The generated
    /// client answers 200 (existing) and 201 (new) alike, so the BFF tells them apart by the stored time; the margin
    /// covers clock differences between the WebUI and Statistics.</summary>
    internal static readonly TimeSpan ExistingMargin = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Task<Contracts.SessionDeviceDataDTO> GetAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var data = riderId is { } rider
                ? await statistics.GetRiderSessionDeviceDataAsync(rider, sessionId, cancellationToken)
                : await statistics.GetOwnSessionDeviceDataAsync(sessionId, cancellationToken);
            return new Contracts.SessionDeviceDataDTO(
                data.Recordings.Select(Map).ToList(),
                data.Samples.Select(sample => new Contracts.DeviceSampleDTO(sample.Time, sample.DistanceMetres, sample.Speed,
                    sample.HeartRate, sample.Power, sample.Cadence, sample.Temperature)).ToList(),
                data.Sets.Select(set => new Contracts.DeviceSetDTO(set.Start, set.End, set.ExtraDistanceRatio,
                    set.DevelopmentMetres)).ToList(),
                data.PowerBests is null ? [] : Map(data.PowerBests));
        });

    public Task<Contracts.RiderPowerBestsDTO> GetPowerBestsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var data = riderId is { } rider
                ? await statistics.GetRiderPowerBestsAsync(rider, null, null, cancellationToken)
                : await statistics.GetOwnPowerBestsAsync(null, null, cancellationToken);
            return new Contracts.RiderPowerBestsDTO(
                data.Bests.Select(best => new Contracts.RiderPowerBestDTO(RiderSessionService.Duration(best.Duration), best.Power, best.Start,
                    best.SessionId, best.FacilityId)).ToList(),
                data.Sessions.Select(session => new Contracts.RiderSessionPowerDTO(session.SessionId, session.FacilityId, session.TimeStart,
                    Map(session.Bests))).ToList(),
                data.Truncated);
        });

    public Task<Contracts.SessionSteadyEffortsDTO> GetSteadyEffortsAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var data = riderId is { } rider
                ? await statistics.GetRiderSessionSteadyEffortsAsync(rider, sessionId, cancellationToken)
                : await statistics.GetOwnSessionSteadyEffortsAsync(sessionId, cancellationToken);
            return new Contracts.SessionSteadyEffortsDTO(
                data.Efforts.Select(effort => new Contracts.SteadyEffortDTO(effort.Start, effort.End, effort.Laps, effort.DistanceMetres, effort.Speed,
                    effort.Power, effort.Drafting, effort.OtherRiders, effort.AirDensity, effort.AirDensityEstimated, effort.DragArea,
                    effort.DragAreaLapMin, effort.DragAreaLapMax)).ToList(),
                data.NoneReason, data.DragAreaMissing, data.TotalMass, data.RollingResistance, data.DrivetrainEfficiency);
        });

    public Task SaveTotalMassAsync(Guid sessionId, double? kilograms, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await AdministrationClientCall.ExecuteNoContent(() =>
                statistics.SaveOwnSessionTotalMassAsync(sessionId, new SaveTotalMassRequest { TotalMass = kilograms }, cancellationToken));
            return true;
        });

    public async Task<DeviceRecordingUpload> UploadAsync(Guid sessionId, Stream content, string fileName, string? contentType,
        CancellationToken cancellationToken = default)
    {
        // Buffered (at most 10 MB) so a retried request sends the whole file again.
        using var buffer = new MemoryStream();
        await CopyLimitedAsync(content, buffer, cancellationToken);
        buffer.Position = 0;
        var started = _clock.GetUtcNow();
        try
        {
            var recording = await statistics.UploadOwnDeviceRecordingAsync(sessionId, new FileParameter(buffer, fileName, contentType), cancellationToken);
            return new DeviceRecordingUpload(Map(recording), recording.UploadedAt < started - ExistingMargin);
        }
        catch (ApiException exception) when (exception.StatusCode is 400 or 401 or 403 or 404 or 413 or 422)
        {
            throw new DeviceRecordingFailure((HttpStatusCode)exception.StatusCode, Code(exception.Response), exception.StatusCode switch
            {
                404 => "The session was not found.",
                401 or 403 => "The device file could not be uploaded.",
                _ => Detail(exception.Response) ?? "The device file could not be uploaded."
            });
        }
    }

    public async Task<bool> DeleteAsync(Guid recordingId, CancellationToken cancellationToken = default)
    {
        try
        {
            await AdministrationClientCall.ExecuteNoContent(() => statistics.DeleteOwnDeviceRecordingAsync(recordingId, cancellationToken));
            return true;
        }
        catch (ApiException exception) when (exception.StatusCode == 404)
        {
            return false;
        }
        catch (ApiException exception) when (exception.StatusCode is 401 or 403)
        {
            throw new HttpRequestException("The recording could not be deleted.", exception, (HttpStatusCode)exception.StatusCode);
        }
    }

    /// <summary>Copies the file, refusing one over the limit before it reaches Statistics.</summary>
    private static async Task CopyLimitedAsync(Stream content, MemoryStream buffer, CancellationToken cancellationToken)
    {
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > DeviceRecordingRoutes.MaxFileBytes)
                throw new DeviceRecordingFailure(HttpStatusCode.RequestEntityTooLarge, Contracts.DeviceRecordingProblems.TooLarge,
                    $"The FIT file may be at most {DeviceRecordingRoutes.MaxFileBytes / (1024 * 1024)} MB.");
            buffer.Write(chunk, 0, read);
        }
    }

    private static IReadOnlyList<Contracts.DevicePowerBestDTO> Map(IEnumerable<DevicePowerBestDTO> bests) =>
        bests.Select(best => new Contracts.DevicePowerBestDTO(RiderSessionService.Duration(best.Duration), best.Power, best.Start)).ToList();

    private static Contracts.DeviceRecordingDTO Map(DeviceRecordingDTO recording) =>
        new(recording.Id, recording.Source, recording.DeviceName, recording.TimeStart, recording.TimeEnd, recording.UploadedAt,
            recording.SpeedAvailable);

    private static string? Code(string? response) => Property(response, "code");

    private static string? Detail(string? response) => Property(response, "detail");

    private static string? Property(string? response, string name)
    {
        if (string.IsNullOrWhiteSpace(response)) return null;
        try
        {
            using var document = JsonDocument.Parse(response);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

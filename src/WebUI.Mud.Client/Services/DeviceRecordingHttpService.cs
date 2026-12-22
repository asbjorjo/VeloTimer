using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>The device recording routes of the BFF, for the WebAssembly renderer.</summary>
public sealed class DeviceRecordingHttpService(HttpClient httpClient) : IDeviceRecordingService
{
    public async Task<SessionDeviceDataDTO> GetAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<SessionDeviceDataDTO>(DeviceRecordingRoutes.DataUrl(sessionId, riderId), cancellationToken)
        ?? new SessionDeviceDataDTO([], [], []);

    public async Task<RiderPowerBestsDTO> GetPowerBestsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderPowerBestsDTO>(DeviceRecordingRoutes.PowerBestsUrl(riderId), cancellationToken)
        ?? new RiderPowerBestsDTO([], [], false);

    public async Task<SessionSteadyEffortsDTO> GetSteadyEffortsAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<SessionSteadyEffortsDTO>(DeviceRecordingRoutes.SteadyEffortsUrl(sessionId, riderId), cancellationToken)
        ?? throw new HttpRequestException("The steady efforts response was empty.");

    public async Task SaveTotalMassAsync(Guid sessionId, double? kilograms, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync(DeviceRecordingRoutes.TotalMassUrl(sessionId), new SaveTotalMassRequest(kilograms), cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<DeviceRecordingUpload> UploadAsync(Guid sessionId, Stream content, string fileName, string? contentType,
        CancellationToken cancellationToken = default)
    {
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(content);
        file.Headers.ContentType = MediaTypeHeaderValue.TryParse(contentType, out var type) ? type : new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, DeviceRecordingRoutes.FilePart, fileName);
        using var response = await httpClient.PostAsync(DeviceRecordingRoutes.UploadUrl(sessionId), form, cancellationToken);
        if (!response.IsSuccessStatusCode) throw await FailureAsync(response, cancellationToken);
        var recording = await response.Content.ReadFromJsonAsync<DeviceRecordingDTO>(cancellationToken)
            ?? throw new HttpRequestException("The upload response was empty.");
        // 201 stored a new recording; 200 is the same file uploaded before.
        return new DeviceRecordingUpload(recording, response.StatusCode == HttpStatusCode.OK);
    }

    public async Task<bool> DeleteAsync(Guid recordingId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.DeleteAsync(DeviceRecordingRoutes.DeleteUrl(recordingId), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        response.EnsureSuccessStatusCode();
        return true;
    }

    private static async Task<HttpRequestException> FailureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? code = null;
        var message = "The device file could not be uploaded.";
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (problem.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (problem.RootElement.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String) code = value.GetString();
                if (problem.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String) message = detail.GetString() ?? message;
            }
        }
        catch (JsonException) { }
        return new DeviceRecordingFailure(response.StatusCode, code, message);
    }
}

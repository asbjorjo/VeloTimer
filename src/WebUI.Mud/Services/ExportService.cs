using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Export;
using VeloTime.Module.Export.Client;
using VeloTime.Module.Export.Interface;
using VeloTime.WebUI.Mud.Client.Conditions;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// The BFF side of session export (docs/session-export-plan.md). The FIT file is built here from the signed-in
/// rider's own session, read from Statistics with their token, so the Export service only ever uploads a rider's own
/// data to the rider's own account. With device recordings the file is the merged activity (api/export-contract.md
/// "Device data"); when the device data can't be read the send fails with a retryable
/// <c>device_data_unavailable</c> before anything is queued, since Strava can't replace the file later.
/// The session's temperature goes in when it is known ("Conditions").
/// </summary>
public sealed class ExportService(IExportClient export, IRiderSessionService sessions, IExportCourseSource? courses = null,
    IDeviceRecordingService? devices = null, ILogger<ExportService>? logger = null,
    IRiderConditionsService? conditions = null) : IExportService
{
    public Task<IReadOnlyList<ExportConnectionDTO>> GetConnectionsAsync(CancellationToken cancellationToken = default) =>
        Call(async () => (IReadOnlyList<ExportConnectionDTO>)(await export.ListOwnExportConnectionsAsync(cancellationToken)).ToList());

    public Task<string> StartConnectAsync(string provider, string returnPath, CancellationToken cancellationToken = default) =>
        Call(async () => (await export.AuthorizeOwnExportConnectionAsync(provider, new StartExportConnectionRequest(returnPath), cancellationToken)).AuthorizeUrl);

    public Task DisconnectAsync(string provider, CancellationToken cancellationToken = default) =>
        Call(async () => { await export.DeleteOwnExportConnectionAsync(provider, cancellationToken); return true; });

    public Task<ExportConnectionDTO> SetAutoExportAsync(string provider, UpdateAutoExportRequest request, CancellationToken cancellationToken = default) =>
        Call(() => export.SetOwnExportAutoExportAsync(provider, request, cancellationToken));

    /// <summary>Finishes a connection from the provider's redirect.</summary>
    public Task<ExportConnectionCompletedDTO> CompleteAsync(string provider, CompleteExportConnectionRequest request, CancellationToken cancellationToken = default) =>
        Call(() => export.CompleteOwnExportConnectionAsync(provider, request, cancellationToken));

    public async Task<ExportJobDTO> SendSessionAsync(Guid sessionId, SendSessionRequest request, CancellationToken cancellationToken = default)
    {
        if (await sessions.GetAsync(null, sessionId, cancellationToken) is not { } session)
            throw new ExportFailure(HttpStatusCode.NotFound, "not_found", "The session was not found.");
        var samples = await sessions.GetSamplesAsync(null, sessionId, cancellationToken);
        // Statistics returns a bounded number of samples; a cut-off file would not match the session's totals.
        if (samples.Truncated)
            throw new ExportFailure(HttpStatusCode.UnprocessableEntity, "too_long", "The session is too long to send.");
        var course = courses is null ? null : await courses.GetAsync(session.Session.FacilityId, cancellationToken);
        var log = logger ?? (ILogger)NullLogger.Instance;
        var device = await ExportDeviceData.ReadForSendAsync(devices, sessionId, log, cancellationToken);
        var activity = ExportActivityBuilder.Build(session.Session, samples, course, device, request.LapPoints,
            await ExportConditions.ReadAsync(conditions, null, sessionId, log, cancellationToken));
        var file = FitActivityWriter.Write(activity);
        var name = Clip(request.Name, ExportLimits.MaximumNameLength);
        var description = request.Description is null ? null : Clip(request.Description, ExportLimits.MaximumDescriptionLength);
        return await Call(() => export.QueueOwnSessionExportAsync(sessionId,
            new QueueSessionExportRequest(request.Provider, "fit", file, name, description, ExportContentHash.Of(session.Session, samples, device), activity.HasPositions, request.Again,
                ExportTextOptions.IsValid(request.Text) ? request.Text : null), cancellationToken));
    }

    public Task<IReadOnlyList<ExportJobDTO>> GetSessionExportsAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        Call(async () => (IReadOnlyList<ExportJobDTO>)(await export.ListOwnSessionExportsAsync(sessionId, cancellationToken)).ToList());

    public Task<IReadOnlyList<ExportLapPointsDTO>> GetLapPointsAsync(CancellationToken cancellationToken = default) =>
        Call(async () => (IReadOnlyList<ExportLapPointsDTO>)(await export.ListOwnExportLapPointsAsync(cancellationToken)).ToList());

    public Task<ExportLapPointsDTO> SaveLapPointsAsync(Guid facilityId, IReadOnlyList<Guid> coursePointIds, CancellationToken cancellationToken = default) =>
        Call(() => export.SetOwnExportLapPointsAsync(facilityId, new UpdateExportLapPointsRequest(coursePointIds), cancellationToken));

    private static string Clip(string value, int length)
    {
        value = value.Trim();
        return value.Length <= length ? value : value[..length];
    }

    private static async Task<T> Call<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (ApiException exception) when (exception.StatusCode is >= 200 and <= 299)
        {
            // The generated client rejects success statuses its contract does not list (204 on delete).
            return default!;
        }
        catch (ApiException exception)
        {
            string? code = null, returnPath = null;
            var message = "The request could not be completed.";
            try
            {
                using var problem = JsonDocument.Parse(exception.Response ?? "");
                if (problem.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (problem.RootElement.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String) code = value.GetString();
                    if (problem.RootElement.TryGetProperty("returnPath", out var path) && path.ValueKind == JsonValueKind.String) returnPath = path.GetString();
                    if (problem.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String) message = detail.GetString() ?? message;
                }
            }
            catch (JsonException) { }
            throw new ExportFailure((HttpStatusCode)exception.StatusCode, code, message, returnPath);
        }
    }
}

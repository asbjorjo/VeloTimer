using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VeloTime.Module.Export;
using VeloTime.Module.Export.Client;
using VeloTime.Module.Export.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// The BFF side of session export (docs/session-export-plan.md). The FIT file is built here from the signed-in
/// rider's own session, read from Statistics with their token, so the Export service only ever uploads a rider's own
/// data to the rider's own account.
/// </summary>
public sealed class ExportService(IExportClient export, IRiderSessionService sessions, IExportCourseSource? courses = null) : IExportService
{
    public Task<IReadOnlyList<ExportConnectionDTO>> GetConnectionsAsync(CancellationToken cancellationToken = default) =>
        Call(async () => (IReadOnlyList<ExportConnectionDTO>)(await export.ListOwnExportConnectionsAsync(cancellationToken)).ToList());

    public Task<string> StartConnectAsync(string provider, string returnPath, CancellationToken cancellationToken = default) =>
        Call(async () => (await export.AuthorizeOwnExportConnectionAsync(provider, new StartExportConnectionRequest(returnPath), cancellationToken)).AuthorizeUrl);

    public Task DisconnectAsync(string provider, CancellationToken cancellationToken = default) =>
        Call(async () => { await export.DeleteOwnExportConnectionAsync(provider, cancellationToken); return true; });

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
        var activity = ExportActivityBuilder.Build(session.Session, samples, course);
        var file = FitActivityWriter.Write(activity);
        var name = Clip(request.Name, ExportLimits.MaximumNameLength);
        var description = request.Description is null ? null : Clip(request.Description, ExportLimits.MaximumDescriptionLength);
        return await Call(() => export.QueueOwnSessionExportAsync(sessionId,
            new QueueSessionExportRequest(request.Provider, "fit", file, name, description, ContentHash(samples), activity.HasPositions, request.Again), cancellationToken));
    }

    public Task<IReadOnlyList<ExportJobDTO>> GetSessionExportsAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        Call(async () => (IReadOnlyList<ExportJobDTO>)(await export.ListOwnSessionExportsAsync(sessionId, cancellationToken)).ToList());

    /// <summary>A hash of the samples the file was built from, so a later recompute can tell the export is out of date.</summary>
    internal static string ContentHash(VeloTime.Module.Statistics.Interface.Data.RiderSessionSamplesDTO samples)
    {
        var text = new StringBuilder();
        foreach (var sample in samples.Samples)
            text.Append(sample.TimeStart.UtcTicks).Append(',').Append(sample.TimeEnd.UtcTicks).Append(',')
                .Append(sample.DistanceMetres.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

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

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VeloTime.Module.Export.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

public sealed class ExportHttpService(HttpClient httpClient) : IExportService
{
    public async Task<IReadOnlyList<ExportConnectionDTO>> GetConnectionsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(ExportRoutes.Connections, cancellationToken);
        await EnsureAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<ExportConnectionDTO>>(cancellationToken) ?? [];
    }

    public async Task<string> StartConnectAsync(string provider, string returnPath, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(ExportRoutes.Authorize(provider), new StartExportConnectionRequest(returnPath), cancellationToken);
        await EnsureAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ExportAuthorizeDTO>(cancellationToken))?.AuthorizeUrl
            ?? throw new HttpRequestException("The connect response was empty.");
    }

    public async Task DisconnectAsync(string provider, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.DeleteAsync(ExportRoutes.Connection(provider), cancellationToken);
        await EnsureAsync(response, cancellationToken);
    }

    public async Task<ExportConnectionDTO> SetAutoExportAsync(string provider, UpdateAutoExportRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync(ExportRoutes.AutoExport(provider), request, cancellationToken);
        await EnsureAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ExportConnectionDTO>(cancellationToken)
            ?? throw new HttpRequestException("The auto-export response was empty.");
    }

    public async Task<ExportJobDTO> SendSessionAsync(Guid sessionId, SendSessionRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(ExportRoutes.SessionExports(sessionId), request, cancellationToken);
        await EnsureAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ExportJobDTO>(cancellationToken)
            ?? throw new HttpRequestException("The export response was empty.");
    }

    public async Task<IReadOnlyList<ExportJobDTO>> GetSessionExportsAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(ExportRoutes.SessionExports(sessionId), cancellationToken);
        await EnsureAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<ExportJobDTO>>(cancellationToken) ?? [];
    }

    public async Task<IReadOnlyList<ExportLapPointsDTO>> GetLapPointsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(ExportRoutes.LapPoints, cancellationToken);
        await EnsureAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<ExportLapPointsDTO>>(cancellationToken) ?? [];
    }

    public async Task<ExportLapPointsDTO> SaveLapPointsAsync(Guid facilityId, IReadOnlyList<Guid> coursePointIds, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync(ExportRoutes.FacilityLapPoints(facilityId), new UpdateExportLapPointsRequest(coursePointIds), cancellationToken);
        await EnsureAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ExportLapPointsDTO>(cancellationToken)
            ?? throw new HttpRequestException("The lap points response was empty.");
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        string? code = null;
        var message = "The request could not be completed.";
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
        throw new ExportFailure(response.StatusCode, code, message);
    }
}

using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// A facility's riding activity for the admin Overview (api/statistics-facility-activity-contract.md): every session
/// counts, private and unowned too, as numbers only. Needs <c>facility.manage</c>, <c>timing.view</c> or
/// <c>timing.manage</c> on the facility.
/// </summary>
public interface IFacilityActivityService
{
    Task<FacilityActivitySeriesDTO> GetSeriesAsync(Guid facilityId, string bucket, int count, string timeZone,
        CancellationToken cancellationToken = default);

    Task<FacilityActivityHeatmapDTO> GetHeatmapAsync(Guid facilityId, int weeks, string timeZone,
        CancellationToken cancellationToken = default);

    /// <summary>Low battery transponders, queued recomputes and the last passing, for Needs attention.</summary>
    Task<FacilityAttentionDTO> GetAttentionAsync(Guid facilityId, CancellationToken cancellationToken = default);
}

public sealed class FacilityActivityHttpService(HttpClient httpClient) : IFacilityActivityService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<FacilityActivitySeriesDTO> GetSeriesAsync(Guid facilityId, string bucket, int count, string timeZone,
        CancellationToken cancellationToken = default) =>
        await client.SendAsync<FacilityActivitySeriesDTO>(HttpMethod.Get,
            $"{Path(facilityId)}?bucket={Uri.EscapeDataString(bucket)}&count={count}&timeZone={Uri.EscapeDataString(timeZone)}", null, cancellationToken)
        ?? throw new InvalidDataException("The facility activity response is missing.");

    public async Task<FacilityActivityHeatmapDTO> GetHeatmapAsync(Guid facilityId, int weeks, string timeZone,
        CancellationToken cancellationToken = default) =>
        await client.SendAsync<FacilityActivityHeatmapDTO>(HttpMethod.Get,
            $"{Path(facilityId)}/heatmap?weeks={weeks}&timeZone={Uri.EscapeDataString(timeZone)}", null, cancellationToken)
        ?? throw new InvalidDataException("The facility activity heatmap response is missing.");

    public async Task<FacilityAttentionDTO> GetAttentionAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<FacilityAttentionDTO>(HttpMethod.Get, $"api/admin/facilities/{facilityId}/attention", null, cancellationToken)
        ?? throw new InvalidDataException("The facility attention response is missing.");

    private static string Path(Guid facilityId) => $"api/admin/facilities/{facilityId}/activity";
}

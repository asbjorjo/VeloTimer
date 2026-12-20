using System.Globalization;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// A facility's riding activity for the admin Overview (api/statistics-facility-activity-contract.md): every session
/// counts, private and unowned too, as numbers only. Needs <c>facility.manage</c>, <c>timing.view</c> or
/// <c>timing.manage</c> on the facility.
/// </summary>
public interface IFacilityActivityService
{
    Task<FacilityActivitySeriesDTO> GetSeriesAsync(Guid facilityId, FacilityActivityPeriod period, string timeZone,
        CancellationToken cancellationToken = default);

    /// <summary>When the track is busy over the same period as the series.</summary>
    Task<FacilityActivityHeatmapDTO> GetHeatmapAsync(Guid facilityId, FacilityActivityPeriod period, string timeZone,
        CancellationToken cancellationToken = default);

    /// <summary>Low battery transponders, queued recomputes and the last passing, for Needs attention.</summary>
    Task<FacilityAttentionDTO> GetAttentionAsync(Guid facilityId, CancellationToken cancellationToken = default);
}

public sealed class FacilityActivityHttpService(HttpClient httpClient) : IFacilityActivityService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<FacilityActivitySeriesDTO> GetSeriesAsync(Guid facilityId, FacilityActivityPeriod period, string timeZone,
        CancellationToken cancellationToken = default) =>
        await client.SendAsync<FacilityActivitySeriesDTO>(HttpMethod.Get,
            $"{Path(facilityId)}?{period.Query(timeZone)}", null, cancellationToken)
        ?? throw new InvalidDataException("The facility activity response is missing.");

    public async Task<FacilityActivityHeatmapDTO> GetHeatmapAsync(Guid facilityId, FacilityActivityPeriod period, string timeZone,
        CancellationToken cancellationToken = default) =>
        await client.SendAsync<FacilityActivityHeatmapDTO>(HttpMethod.Get,
            $"{Path(facilityId)}/heatmap?{period.Query(timeZone)}", null, cancellationToken)
        ?? throw new InvalidDataException("The facility activity heatmap response is missing.");

    public async Task<FacilityAttentionDTO> GetAttentionAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<FacilityAttentionDTO>(HttpMethod.Get, $"api/admin/facilities/{facilityId}/attention", null, cancellationToken)
        ?? throw new InvalidDataException("The facility attention response is missing.");

    private static string Path(Guid facilityId) => $"api/admin/facilities/{facilityId}/activity";
}

/// <summary>
/// The period of the facility activity series and heatmap: the last <see cref="Count"/> buckets up to now, or, with
/// <see cref="From"/> and <see cref="To"/>, the buckets from <see cref="From"/> up to <see cref="To"/> (exclusive UTC
/// instants; the Overview sends local midnights).
/// </summary>
public sealed record FacilityActivityPeriod(string Bucket, int Count, DateTimeOffset? From = null, DateTimeOffset? To = null)
{
    /// <summary>The query string for the BFF routes.</summary>
    public string Query(string timeZone)
    {
        var query = $"bucket={Uri.EscapeDataString(Bucket)}&count={Count.ToString(CultureInfo.InvariantCulture)}&timeZone={Uri.EscapeDataString(timeZone)}";
        if (From is { } from && To is { } to)
            query += $"&from={Uri.EscapeDataString(from.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture))}&to={Uri.EscapeDataString(to.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture))}";
        return query;
    }
}

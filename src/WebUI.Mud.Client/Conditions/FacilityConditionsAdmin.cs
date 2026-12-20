using System.Globalization;
using VeloTime.Module.Conditions.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.Conditions;

/// <summary>
/// A facility's conditions for its admins (api/conditions-contract.md, "Admin"): settings, sources and stored history,
/// also when the facility does not publish them. Needs <c>facility.manage</c> on the facility.
/// </summary>
public interface IFacilityConditionsAdminService
{
    Task<FacilityConditionsStatusDTO> GetStatusAsync(Guid facilityId, CancellationToken cancellationToken = default);
    /// <summary><paramref name="bucket"/> is <c>hour</c> or <c>day</c>; the range defaults to 30 days of hours.</summary>
    Task<FacilityConditionsHistoryDTO> GetHistoryAsync(Guid facilityId, string bucket, DateTimeOffset? from, DateTimeOffset? to,
        CancellationToken cancellationToken = default);
    /// <summary>Fetches MET station observations from <paramref name="from"/> onwards, then keeps following.</summary>
    Task StartObservationsAsync(Guid facilityId, DateTimeOffset from, CancellationToken cancellationToken = default);
}

/// <summary>Through the WebUI host: <c>/api/admin/facilities/{id}/conditions</c>, <c>.../history</c> and <c>.../observations</c>.</summary>
public sealed class FacilityConditionsAdminHttpService(HttpClient httpClient) : IFacilityConditionsAdminService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<FacilityConditionsStatusDTO> GetStatusAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<FacilityConditionsStatusDTO>(HttpMethod.Get, Path(facilityId), null, cancellationToken)
        ?? throw new InvalidDataException("The conditions status response is missing.");

    public async Task<FacilityConditionsHistoryDTO> GetHistoryAsync(Guid facilityId, string bucket, DateTimeOffset? from,
        DateTimeOffset? to, CancellationToken cancellationToken = default) =>
        await client.SendAsync<FacilityConditionsHistoryDTO>(HttpMethod.Get, HistoryPath(facilityId, bucket, from, to), null, cancellationToken)
        ?? throw new InvalidDataException("The conditions history response is missing.");

    public async Task StartObservationsAsync(Guid facilityId, DateTimeOffset from, CancellationToken cancellationToken = default) =>
        await client.SendAsync<object>(HttpMethod.Post, $"{Path(facilityId)}/observations",
            new ObservationBackfillRequest { From = from.ToUniversalTime() }, cancellationToken);

    private static string Path(Guid facilityId) => $"api/admin/facilities/{facilityId:D}/conditions";

    public static string HistoryPath(Guid facilityId, string bucket, DateTimeOffset? from, DateTimeOffset? to)
    {
        var query = new List<string> { $"bucket={Uri.EscapeDataString(bucket)}" };
        if (from is { } start) query.Add($"from={Uri.EscapeDataString(start.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))}");
        if (to is { } end) query.Add($"to={Uri.EscapeDataString(end.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))}");
        return $"{Path(facilityId)}/history?{string.Join('&', query)}";
    }
}

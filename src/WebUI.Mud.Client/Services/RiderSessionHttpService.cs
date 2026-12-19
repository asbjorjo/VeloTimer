using System.Net;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public sealed class RiderSessionHttpService(HttpClient httpClient) : IRiderSessionService
{
    public async Task<RiderSessionsPageDTO> ListAsync(Guid? riderId, Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize,
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderSessionsPageDTO>(RiderSessionRoutes.ListUrl(facilityId, from, to, offset, pageSize, riderId), cancellationToken)
        ?? throw new HttpRequestException("The sessions response was empty.");

    public async Task<RiderSessionDetailDTO?> GetAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"{RiderSessionRoutes.SessionsUrl(riderId)}/{id:D}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RiderSessionDetailDTO>(cancellationToken);
    }

    public async Task<IReadOnlyList<RiderSessionEntryDTO>> GetEntriesAsync(Guid? riderId, Guid id, Guid? statisticsItemId,
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<RiderSessionEntryDTO>>(
            $"{RiderSessionRoutes.SessionsUrl(riderId)}/{id:D}/entries" + (statisticsItemId is { } item ? $"?statisticsItemId={item:D}" : ""),
            cancellationToken) ?? [];

    public async Task<RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderSessionSamplesDTO>(RiderSessionRoutes.SamplesUrl(id, riderId), cancellationToken)
        ?? new RiderSessionSamplesDTO([], false);

    public async Task<RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderSessionSamplesDTO>(RiderSessionRoutes.SamplesUrl(id, riderId, from, to), cancellationToken)
        ?? new RiderSessionSamplesDTO([], false);

    public async Task<IReadOnlyList<RiderSessionEntryDTO>> GetPartsAsync(Guid? riderId, Guid id, Guid entryId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<RiderSessionEntryDTO>>(RiderSessionRoutes.PartsUrl(id, entryId, riderId), cancellationToken) ?? [];

    public async Task<RiderSessionSetsDTO> GetSetsAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderSessionSetsDTO>(RiderSessionRoutes.SetsUrl(id, riderId), cancellationToken)
        ?? new RiderSessionSetsDTO([], [], false);

    public async Task<RiderItemTrendDTO> GetTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderItemTrendDTO>(RiderSessionRoutes.TrendUrl(statisticsItemId, limit, riderId, from, to), cancellationToken)
        ?? new RiderItemTrendDTO(statisticsItemId, []);

    public async Task<RiderDropOffTrendDTO> GetDropOffTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, double? maxSeconds, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderDropOffTrendDTO>(RiderSessionRoutes.DropOffUrl(statisticsItemId, limit, riderId, maxSeconds, from, to), cancellationToken)
        ?? new RiderDropOffTrendDTO(statisticsItemId, []);

    public async Task<IReadOnlyList<Guid>> GetSelectedItemsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
        (await httpClient.GetFromJsonAsync<RiderSessionItemsDTO>(RiderSessionRoutes.SelectedItemsUrl(riderId), cancellationToken))?.StatisticsItemIds ?? [];

    public async Task<IReadOnlyList<Guid>> SaveSelectedItemsAsync(IReadOnlyList<Guid> statisticsItemIds, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync(RiderSessionRoutes.SelectedItems, new RiderSessionItemsDTO(statisticsItemIds), cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RiderSessionItemsDTO>(cancellationToken))?.StatisticsItemIds ?? [];
    }

    public async Task<RiderProfileDTO?> GetRiderProfileAsync(Guid riderId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(RiderSessionRoutes.ProfileUrl(riderId), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RiderProfileDTO>(cancellationToken);
    }

    public async Task<RiderPersonalBestsDTO> GetPersonalBestsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderPersonalBestsDTO>(RiderSessionRoutes.PersonalBestsUrl(riderId), cancellationToken)
        ?? throw new HttpRequestException("The personal bests response was empty.");

    public async Task<RiderItemTopResultsDTO> GetTopResultsAsync(Guid? riderId, Guid statisticsItemId, int limit,
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderItemTopResultsDTO>(RiderSessionRoutes.TopResultsUrl(statisticsItemId, limit, riderId), cancellationToken)
        ?? new RiderItemTopResultsDTO(statisticsItemId, false, []);

    public async Task<RiderActivitySeriesDTO> GetActivityAsync(Guid? riderId, DateTimeOffset from, DateTimeOffset? to, string bucket, string timeZone,
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderActivitySeriesDTO>(RiderSessionRoutes.ActivitySeriesUrl(riderId, from, to, bucket, timeZone), cancellationToken)
        ?? throw new HttpRequestException("The activity response was empty.");
}

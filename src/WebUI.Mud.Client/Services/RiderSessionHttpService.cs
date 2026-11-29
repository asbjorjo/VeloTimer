using System.Net;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public sealed class RiderSessionHttpService(HttpClient httpClient) : IRiderSessionService
{
    public async Task<RiderSessionsPageDTO> ListAsync(Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize,
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderSessionsPageDTO>(RiderSessionRoutes.ListUrl(facilityId, from, to, offset, pageSize), cancellationToken)
        ?? throw new HttpRequestException("The sessions response was empty.");

    public async Task<RiderSessionDetailDTO?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"{RiderSessionRoutes.Sessions}/{id:D}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RiderSessionDetailDTO>(cancellationToken);
    }

    public async Task<IReadOnlyList<RiderSessionEntryDTO>> GetEntriesAsync(Guid id, Guid? statisticsItemId,
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<RiderSessionEntryDTO>>(
            $"{RiderSessionRoutes.Sessions}/{id:D}/entries" + (statisticsItemId is { } item ? $"?statisticsItemId={item:D}" : ""),
            cancellationToken) ?? [];

    public async Task<RiderSessionSamplesDTO> GetSamplesAsync(Guid id, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderSessionSamplesDTO>($"{RiderSessionRoutes.Sessions}/{id:D}/samples", cancellationToken)
        ?? new RiderSessionSamplesDTO([], false);

    public async Task<RiderItemTrendDTO> GetTrendAsync(Guid statisticsItemId, int limit, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderItemTrendDTO>(RiderSessionRoutes.TrendUrl(statisticsItemId, limit), cancellationToken)
        ?? new RiderItemTrendDTO(statisticsItemId, []);

    public async Task<IReadOnlyList<Guid>> GetSelectedItemsAsync(CancellationToken cancellationToken = default) =>
        (await httpClient.GetFromJsonAsync<RiderSessionItemsDTO>(RiderSessionRoutes.SelectedItems, cancellationToken))?.StatisticsItemIds ?? [];

    public async Task<IReadOnlyList<Guid>> SaveSelectedItemsAsync(IReadOnlyList<Guid> statisticsItemIds, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync(RiderSessionRoutes.SelectedItems, new RiderSessionItemsDTO(statisticsItemIds), cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RiderSessionItemsDTO>(cancellationToken))?.StatisticsItemIds ?? [];
    }
}

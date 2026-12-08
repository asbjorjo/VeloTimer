using System.Globalization;
using System.Net;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public class StatisticsHttpService(HttpClient httpClient) : IStatisticsService
{
    public async Task<HallOfFameView> GetHallOfFameAsync(HallOfFameRequest request, CancellationToken cancellationToken = default)
    {
        using var query = new FormUrlEncodedContent(HallOfFameQuery.ToQuery(request));
        var url = HallOfFameQuery.Path.TrimStart('/') + "?" + await query.ReadAsStringAsync(cancellationToken);
        return await httpClient.GetFromJsonAsync<HallOfFameView>(url, cancellationToken)
            ?? throw new HttpRequestException("The Hall of Fame response was empty.");
    }

    public async Task<HallOfFameCategoriesDTO> GetHallOfFameCategoriesAsync(Guid? facilityId, string? sport = null, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, string?>();
        if (facilityId is { } facility) values["facilityId"] = facility.ToString("D");
        if (sport is not null) values["sport"] = sport;
        using var query = new FormUrlEncodedContent(values);
        var url = HallOfFameQuery.CategoriesPath.TrimStart('/') + "?" + await query.ReadAsStringAsync(cancellationToken);
        return await httpClient.GetFromJsonAsync<HallOfFameCategoriesDTO>(url, cancellationToken)
            ?? throw new HttpRequestException("The Hall of Fame categories response was empty.");
    }

    public async Task<PublicStatisticsDiscoveryDTO> GetPublicDiscoveryAsync(CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<PublicStatisticsDiscoveryDTO>(
            PublicStatisticsQuery.DiscoveryPath.TrimStart('/'), cancellationToken)
        ?? throw new HttpRequestException("The public statistics discovery response was empty.");

    public async Task<PublicStatisticsResultsPageDTO> GetPublicResultsAsync(
        GetPublicStatisticsResultsRequest request, CancellationToken cancellationToken = default)
    {
        request = PublicStatisticsQuery.Normalize(request);
        if (PublicStatisticsQuery.Validate(request).Count != 0)
            throw new HttpRequestException("Invalid public statistics filters or cursor.", null, HttpStatusCode.BadRequest);
        using var query = new FormUrlEncodedContent(PublicStatisticsQuery.ToQuery(request));
        var url = PublicStatisticsQuery.ResultsPath.TrimStart('/') + "?" + await query.ReadAsStringAsync(cancellationToken);
        return await httpClient.GetFromJsonAsync<PublicStatisticsResultsPageDTO>(url, cancellationToken)
            ?? throw new HttpRequestException("The public statistics results response was empty.");
    }

    public async Task<IReadOnlyList<BestStatisticsResultView>> GetBestResultsAsync(Guid? facilityId = null,
        DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken cancellationToken = default, string? sport = null)
    {
        var parameters = new Dictionary<string, string>();
        if (facilityId.HasValue)
            parameters["facilityId"] = facilityId.Value.ToString();
        else if (sport is not null)
            parameters["sport"] = sport;
        if (from.HasValue)
            parameters["from"] = from.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        if (to.HasValue)
            parameters["to"] = to.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        using var query = new FormUrlEncodedContent(parameters);
        var url = "api/statistics/best-results?" + await query.ReadAsStringAsync(cancellationToken);
        return await httpClient.GetFromJsonAsync<List<BestStatisticsResultView>>(url, cancellationToken)
            ?? throw new HttpRequestException("The statistics response was empty.");
    }

    public async Task<ActivitySummaryDTO> GetActivityAsync(DateTimeOffset from, DateTimeOffset? to = null, Guid? facilityId = null,
        CancellationToken cancellationToken = default, string? sport = null)
    {
        var parameters = new Dictionary<string, string> { ["from"] = from.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) };
        if (to.HasValue)
            parameters["to"] = to.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        if (facilityId.HasValue)
            parameters["facilityId"] = facilityId.Value.ToString();
        else if (sport is not null)
            parameters["sport"] = sport;
        using var query = new FormUrlEncodedContent(parameters);
        var url = "api/statistics/activity?" + await query.ReadAsStringAsync(cancellationToken);
        return await httpClient.GetFromJsonAsync<ActivitySummaryDTO>(url, cancellationToken)
            ?? throw new HttpRequestException("The activity response was empty.");
    }

    public async Task<PublicLapTotalsDTO> GetLapTotalsAsync(PublicLapTotalsRequest request, CancellationToken cancellationToken = default)
    {
        var parameters = PublicFacilityStatisticsQuery.ToQuery(request);
        if (request.FacilityId is { } facility)
            parameters["facilityId"] = facility.ToString("D");
        using var query = new FormUrlEncodedContent(parameters);
        var url = "api/statistics/lap-totals?" + await query.ReadAsStringAsync(cancellationToken);
        return await httpClient.GetFromJsonAsync<PublicLapTotalsDTO>(url, cancellationToken)
            ?? throw new HttpRequestException("The lap totals response was empty.");
    }
}

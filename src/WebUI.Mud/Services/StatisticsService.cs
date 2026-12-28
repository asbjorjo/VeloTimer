using System.Globalization;
using System.Net;
using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

public class StatisticsService(
    IStatisticsClient statistics,
    WebUiCache cache) : IStatisticsService
{
    public Task<HallOfFameView> GetHallOfFameAsync(Contracts.HallOfFameRequest request,
        CancellationToken cancellationToken = default)
    {
        _ = Contracts.HallOfFameQuery.ToQuery(request);
        return PublicCall(async () =>
        {
            var response = await statistics.GetHallOfFameAsync(request.Category, request.FacilityId?.ToString("D"), request.Sport, request.Gender, request.AgeGroup, cancellationToken);
            if (response.Times.Count > Contracts.HallOfFameQuery.Limit || response.Laps.Count > Contracts.HallOfFameQuery.Limit)
                throw new HttpRequestException("The Hall of Fame response exceeded its row limit.", null, HttpStatusCode.BadGateway);
            var names = new Dictionary<Guid, string>();
            try
            {
                foreach (var id in response.Times.Select(row => row.FacilityId).Distinct())
                    names.Add(id, await GetFacilityNameAsync(id, cancellationToken));
            }
            catch (Module.Facilities.Client.ApiException exception)
            {
                throw new HttpRequestException("Result facilities could not be loaded.", exception, HttpStatusCode.BadGateway);
            }
            return new HallOfFameView(response.IsAvailable,
                response.Times.Select(row => new HallOfFameTimeView(row.ProfileName,
                    StatisticsDurationTransport.Parse(row.Duration) ?? throw new InvalidDataException("A result duration was missing."),
                    row.SpeedMetresPerSecond, names[row.FacilityId])).ToList(),
                response.Laps.Select(row => new Contracts.HallOfFameLapsDTO(row.ProfileName, row.LapCount, row.TotalDistanceMetres)).ToList());
        }, cancellationToken);
    }

    public Task<Contracts.HallOfFameCategoriesDTO> GetHallOfFameCategoriesAsync(Guid? facilityId, string? sport = null,
        CancellationToken cancellationToken = default) =>
        PublicCall(async () =>
        {
            var response = await statistics.GetHallOfFameCategoriesAsync(sport, facilityId?.ToString("D"), cancellationToken);
            if (response?.Categories is not { Count: > 0 } categories || categories.Any(category => !Contracts.HallOfFameQuery.IsCategorySlug(category)))
                throw new HttpRequestException("The Hall of Fame categories response is invalid.", null, HttpStatusCode.BadGateway);
            return new Contracts.HallOfFameCategoriesDTO(response.Sport, categories.ToList());
        }, cancellationToken);

    public Task<Contracts.PublicStatisticsDiscoveryDTO> GetPublicDiscoveryAsync(CancellationToken cancellationToken = default) =>
        PublicCall(async () =>
        {
            var response = await statistics.GetPublicStatisticsDiscoveryAsync(cancellationToken);
            return new Contracts.PublicStatisticsDiscoveryDTO(
                response.Items.Select(item => new Contracts.StatisticsItemDTO(
                    item.Id, item.Name, item.Description, item.Distance,
                    StatisticsDurationTransport.Parse(item.MinDuration), StatisticsDurationTransport.Parse(item.MaxDuration))
                    { DistanceMode = (Contracts.StatisticsDistanceMode?)item.DistanceMode }).ToList(),
                response.Configurations.Select(config => new Contracts.PublicStatisticsConfigurationDTO(
                    config.Id, config.StatisticsItemId, config.FacilityId, (Contracts.StatisticsConfigurationType)config.Type,
                    config.CoursePointStart, config.CoursePointStartName, config.CoursePointEnd, config.CoursePointEndName,
                    config.ParentConfigId, config.Repetitions)).ToList(),
                response.UnavailableConfigurations.Select(option => new Contracts.UnavailablePublicStatisticsConfigurationDTO(
                    new Contracts.StatisticsConfigurationDTO(option.Configuration.Id, option.Configuration.StatisticsItemId,
                        (Contracts.StatisticsConfigurationType)option.Configuration.Type, option.Configuration.CoursePointStart,
                        option.Configuration.CoursePointEnd, option.Configuration.ParentConfigId, option.Configuration.Repetitions,
                        StatisticsDurationTransport.Parse(option.Configuration.MinDuration),
                        StatisticsDurationTransport.Parse(option.Configuration.MaxDuration))
                    { RequiredCoursePoints = StatisticsRequiredPointsTransport.Map(option.Configuration) },
                    (Contracts.PublicStatisticsConfigurationUnavailableReason)option.Reason)).ToList());
        }, cancellationToken);

    public Task<Contracts.PublicStatisticsResultsPageDTO> GetPublicResultsAsync(
        Contracts.GetPublicStatisticsResultsRequest request, CancellationToken cancellationToken = default)
    {
        request = Contracts.PublicStatisticsQuery.Normalize(request);
        if (Contracts.PublicStatisticsQuery.Validate(request).Count != 0)
            throw new HttpRequestException("Invalid public statistics filters or cursor.", null, HttpStatusCode.BadRequest);
        var query = Contracts.PublicStatisticsQuery.ToQuery(request);
        string? Value(string key) => query.TryGetValue(key, out var value) ? value : null;
        return PublicCall(async () =>
        {
            var response = await statistics.GetPublicStatisticsResultsAsync(
                Value("facilityId"), Value("itemId"), Value("configurationId"), Value("name"),
                Value("minTime"), Value("maxTime"), Value("minSpeed"), Value("maxSpeed"),
                Value("cursor"), Value("direction"), cancellationToken);
            if (response.Items.Count > Contracts.PublicStatisticsQuery.PageSize)
                throw new HttpRequestException("The public statistics page exceeded its row limit.", null, HttpStatusCode.BadGateway);
            return new Contracts.PublicStatisticsResultsPageDTO(
                response.Items.Select(row => new Contracts.PublicStatisticsResultDTO(
                    row.Id, row.ProfileName, row.StatisticsItemId, row.StatisticsItemConfigId, row.FacilityId,
                    TimeSpan.Parse(row.Duration, CultureInfo.InvariantCulture), row.SpeedKmh, row.TimeEnd, row.DernyPaced,
                    (Contracts.LeaderboardExclusionKind?)row.LeaderboardExclusion)).ToList(),
                MapCursor(response.Previous), MapCursor(response.Next));
        }, cancellationToken);
    }

    public Task<Contracts.PublicLapTotalsDTO> GetLapTotalsAsync(Contracts.PublicLapTotalsRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = Contracts.PublicFacilityStatisticsQuery.ToQuery(request);
        string? Value(string key) => query.TryGetValue(key, out var value) ? value : null;
        return PublicCall(async () =>
        {
            var response = request.FacilityId is { } facility
                ? await statistics.GetPublicFacilityLapTotalsAsync(facility.ToString("D"), Value("from"), Value("to"),
                    Value("limit"), Value("measure"), Value("timeZone"), cancellationToken)
                : await statistics.GetPublicLapTotalsAsync(Value("from"), Value("to"), Value("limit"), Value("measure"),
                    Value("sport"), cancellationToken);
            if (response.Rows.Count > request.Limit)
                throw new HttpRequestException("The lap totals response exceeded its row limit.", null, HttpStatusCode.BadGateway);
            return new Contracts.PublicLapTotalsDTO(response.IsAvailable, response.StatisticsItemId,
                response.Rows.Select(row => new Contracts.PublicLapTotalsRowDTO(row.Rank, row.ProfileName, row.LapCount,
                    row.TotalDistanceMetres)).ToList());
        }, cancellationToken);
    }

    private static Contracts.PublicStatisticsCursorDTO? MapCursor(PublicStatisticsCursorDTO? cursor)
    {
        if (cursor is null) return null;
        var mapped = new Contracts.PublicStatisticsCursorDTO(cursor.TimeEnd, cursor.Id);
        // Validate without rounding/truncating the persisted PostgreSQL timestamp.
        _ = Contracts.PublicStatisticsQuery.FormatCursor(mapped);
        return mapped;
    }

    private static async Task<T> PublicCall<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action();
        }
        catch (Module.Statistics.Client.ApiException exception)
        {
            var status = exception.StatusCode is 400 or 401 or 402 or 403 or 404 or 409 or 503
                ? (HttpStatusCode)exception.StatusCode : HttpStatusCode.BadGateway;
            throw new HttpRequestException(exception.StatusCode == 400
                ? "Select an available configuration and valid public statistics filters."
                : exception.StatusCode == 402 ? "This facility's results are not published."
                : "Public statistics could not be loaded.", exception, status);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException("Public statistics is temporarily unavailable.", exception, HttpStatusCode.ServiceUnavailable);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidDataException or Newtonsoft.Json.JsonException)
        {
            throw new HttpRequestException("The public statistics response was invalid.", exception, HttpStatusCode.BadGateway);
        }
    }

    public async Task<IReadOnlyList<BestStatisticsResultView>> GetBestResultsAsync(Guid? facilityId = null,
        DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken cancellationToken = default, string? sport = null)
    {
        if (facilityId == Guid.Empty || (from.HasValue && to.HasValue && from >= to))
            throw new HttpRequestException("Provide a nonempty facility ID and a time range with from before to.", null, HttpStatusCode.BadRequest);

        try
        {
            var results = await statistics.GetBestStatisticsResultsAsync(facilityId, from, to, facilityId is null ? sport : null, cancellationToken);
            var names = new Dictionary<Guid, string>();
            foreach (var id in results.Select(result => result.FacilityId).Distinct())
            {
                names.Add(id, await GetFacilityNameAsync(id, cancellationToken));
            }

            var items = await GetItemDistancesAsync(cancellationToken);
            return BestStatisticsResultView.Sort(results.Select(result =>
            {
                var item = items.GetValueOrDefault(result.StatisticsItemId);
                return new BestStatisticsResultView(
                    result.Id, result.StatisticsItemName, result.ProfileName, names[result.FacilityId],
                    TimeSpan.Parse(result.Duration, CultureInfo.InvariantCulture), result.Speed, item.Distance, item.IsLap);
            }));
        }
        catch (Module.Statistics.Client.ApiException exception)
        {
            throw new HttpRequestException("Statistics could not be loaded.", exception, (HttpStatusCode)exception.StatusCode);
        }
        catch (Module.Facilities.Client.ApiException exception)
        {
            throw new HttpRequestException("Result facilities could not be loaded.", exception, HttpStatusCode.BadGateway);
        }
    }

    /// <summary>
    /// Item distances and lap flags for ordering result lists; ordering falls back to item names when discovery is
    /// unavailable. Shared through the WebUI cache, because discovery resolves every configuration's course points and
    /// Today asks for best results on every refresh of every open front page; definition edits evict it.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, (double? Distance, bool IsLap)>> GetItemDistancesAsync(CancellationToken cancellationToken)
    {
        try
        {
            var items = await cache.GetPublicAsync(
                "statistics-item-distances", "item-distance-v1", "all",
                async (IStatisticsClient client, CancellationToken token) =>
                    (await client.GetPublicStatisticsDiscoveryAsync(token)).Items.Select(item =>
                    {
                        var lap = (Contracts.StatisticsDistanceMode?)item.DistanceMode == Contracts.StatisticsDistanceMode.CourseLayout;
                        return new ItemDistanceSnapshot
                        {
                            Id = item.Id, IsLap = lap, Distance = lap || item.Distance <= 0 ? null : item.Distance
                        };
                    }).ToArray(),
                [StatisticsAdministrationService.DefinitionsTag], cancellationToken);
            return items.ToDictionary(item => item.Id, item => (item.Distance, item.IsLap));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or Module.Statistics.Client.ApiException or InvalidDataException or OperationCanceledException)
        {
            return new Dictionary<Guid, (double?, bool)>();
        }
    }

    public async Task<VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO> GetActivityAsync(DateTimeOffset from, DateTimeOffset? to = null, Guid? facilityId = null,
        CancellationToken cancellationToken = default, string? sport = null)
    {
        try
        {
            var response = await statistics.GetActivitySummaryAsync(from, to, facilityId, facilityId is null ? sport : null, cancellationToken);
            return new VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO(response.Sessions, response.Riders, response.ActiveNow, response.DistanceMetres,
                TimeSpan.Parse(response.ActiveWindow, CultureInfo.InvariantCulture),
                response.AsOfUtc);
        }
        catch (Module.Statistics.Client.ApiException exception)
        {
            throw new HttpRequestException("Activity could not be loaded.", exception, (HttpStatusCode)exception.StatusCode);
        }
        catch (FormatException exception)
        {
            throw new HttpRequestException("The activity response was invalid.", exception, HttpStatusCode.BadGateway);
        }
    }

    private Task<string> GetFacilityNameAsync(Guid facilityId, CancellationToken cancellationToken) =>
        cache.GetPublicAsync(
            "facility-name", "string-v1", facilityId.ToString("N"),
            async (IFacilitiesClient factoryClient, CancellationToken token) =>
            {
                var facility = await factoryClient.GetFacilityAsync(facilityId, token);
                if (facility is null || facility.Id != facilityId || string.IsNullOrWhiteSpace(facility.Name))
                    throw new HttpRequestException("The result facility could not be resolved.", null, HttpStatusCode.BadGateway);
                return facility.Name;
            },
            [FacilitiesCacheTags.Relationships], cancellationToken);
}

/// <summary>A cached item distance: a flat class, because the module cache serializer cannot read positional records.</summary>
internal sealed class ItemDistanceSnapshot
{
    public Guid Id { get; set; }
    public double? Distance { get; set; }
    public bool IsLap { get; set; }
}

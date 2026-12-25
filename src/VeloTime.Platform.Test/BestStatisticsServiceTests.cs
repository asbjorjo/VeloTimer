using System.Net;
using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.Platform.Test;

public sealed class BestStatisticsServiceTests
{
    [Fact]
    public async Task BestResults_ForwardsFiltersAndResolvesEachFacilityOnce()
    {
        var facilityId = Guid.NewGuid();
        var from = DateTimeOffset.UtcNow.AddDays(-30);
        var to = from.AddDays(30);
        using var cancellation = new CancellationTokenSource();
        var lapItem = Guid.NewGuid();
        var sprintItem = Guid.NewGuid();
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, args) =>
        {
            // Item definitions give each result its distance and lap flag for ordering.
            if (method.Name == nameof(IStatisticsClient.GetPublicStatisticsDiscoveryAsync))
                return new PublicStatisticsDiscoveryDTO
                {
                    Items =
                    [
                        new StatisticsItemDTO { Id = sprintItem, Name = "Sprint", Description = "", Distance = 200 },
                        new StatisticsItemDTO { Id = lapItem, Name = "Lap", Description = "", Distance = 0, DistanceMode = 1 }
                    ],
                    Configurations = [],
                    UnavailableConfigurations = []
                };
            Assert.Equal(nameof(IStatisticsClient.GetBestStatisticsResultsAsync), method.Name);
            Assert.Equal(facilityId, args[0]);
            Assert.Equal(from, args[1]);
            Assert.Equal(to, args[2]);
            Assert.Null(args[3]); // one facility: the sport is ignored
            Assert.Equal(cancellation.Token, args[4]);
            return new List<BestStatisticsResultDTO>
            {
                new() { Id = Guid.NewGuid(), StatisticsItemId = sprintItem, StatisticsItemName = "Sprint", ProfileName = "Another rider",
                    FacilityId = facilityId, Duration = "00:00:15", Speed = 48 },
                new() { Id = Guid.NewGuid(), StatisticsItemId = lapItem, StatisticsItemName = "Lap", ProfileName = "Public rider",
                    FacilityId = facilityId, Duration = "00:00:20.1234567", Speed = 45 }
            };
        });
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilitiesClient>((method, args) =>
        {
            Assert.Equal(nameof(IFacilitiesClient.GetFacilityAsync), method.Name);
            Assert.Equal(facilityId, args[0]);
            return new FacilityDTO { Id = facilityId, Name = "Arena" };
        });
        using var cache = new WebUiCacheTestHost(facilities, statistics);
        var service = new StatisticsService(statistics, cache.Cache);

        var rows = await service.GetBestResultsAsync(facilityId, from, to, cancellation.Token, "LongTrackSkating");
        // Today refreshes best results every minute on every open page; item definitions are shared through the cache.
        _ = await service.GetBestResultsAsync(facilityId, from, to, cancellation.Token, "LongTrackSkating");
        Assert.Single(((PlatformServiceTests.TestProxy)(object)statistics).Calls,
            call => call.Method.Name == nameof(IStatisticsClient.GetPublicStatisticsDiscoveryAsync));

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal("Arena", row.FacilityName));
        Assert.Equal("Public rider", rows[0].ProfileName);
        Assert.Equal(TimeSpan.Parse("00:00:20.1234567"), rows[0].Duration);
        Assert.Equal(45, rows[0].Speed);
        // The lap is listed first even though the API returned it last; the sprint carries its distance.
        Assert.True(rows[0].IsLapItem);
        Assert.Equal(200, rows[1].ItemDistanceMetres);
        Assert.Single(((PlatformServiceTests.TestProxy)(object)facilities).Calls);
    }

    [Fact]
    public async Task BestResults_EmptyDataDoesNotRequestFacilities()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, _) =>
            method.Name == nameof(IStatisticsClient.GetPublicStatisticsDiscoveryAsync)
                ? new PublicStatisticsDiscoveryDTO { Items = [], Configurations = [], UnavailableConfigurations = [] }
                : new List<BestStatisticsResultDTO>());
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilitiesClient>((_, _) => throw new InvalidOperationException());
        using var cache = new WebUiCacheTestHost(facilities, statistics);
        Assert.Empty(await new StatisticsService(statistics, cache.Cache).GetBestResultsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BestResults_SurfacesFacilityFailures(bool missing)
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((_, _) =>
            new List<BestStatisticsResultDTO> { new() { FacilityId = Guid.NewGuid(), Duration = "00:00:20" } });
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilitiesClient>((_, _) => missing
            ? new FacilityDTO { Name = "" }
            : throw new VeloTime.Module.Facilities.Client.ApiException("secret", 404, "secret body", null!, null!));
        using var cache = new WebUiCacheTestHost(facilities);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new StatisticsService(statistics, cache.Cache).GetBestResultsAsync());
        Assert.Equal(HttpStatusCode.BadGateway, error.StatusCode);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public async Task BestResults_SurfacesStatisticsFailures()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((_, _) =>
            throw new VeloTime.Module.Statistics.Client.ApiException("secret", 503, "secret body", null!, null!));
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilitiesClient>((_, _) => throw new InvalidOperationException());
        using var cache = new WebUiCacheTestHost(facilities);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new StatisticsService(statistics, cache.Cache).GetBestResultsAsync());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.DoesNotContain("secret", error.Message);
    }
}

using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Client = VeloTime.Module.Statistics.Client;

namespace VeloTime.Platform.Test;

/// <summary>
/// Definitions served from the distributed cache (a later request, another replica, or after the local
/// entry expired) must deserialize with the production serializer, not only the first in-memory hit.
/// </summary>
public class StatisticsDefinitionCacheSerializationTests
{
    [Fact]
    public async Task ConfigurationsWithRequiredPoints_AreReadBackFromDistributedCache()
    {
        var itemId = Guid.NewGuid();
        var layoutId = Guid.NewGuid();
        Guid simpleId = Guid.NewGuid(), plainId = Guid.NewGuid(), multiId = Guid.NewGuid();
        Guid start = Guid.NewGuid(), end = Guid.NewGuid();
        var points = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var calls = 0;
        var statistics = PlatformServiceTests.TestProxy.Create<Client.IStatisticsClient>((method, _) =>
        {
            calls++;
            if (method.Name == nameof(Client.IStatisticsClient.ListStatisticsItemsAsync))
                return new List<Client.StatisticsItemDTO>
                {
                    new() { Id = itemId, Name = "Lap", Description = "", Distance = 250, DistanceMode = 0, MinDuration = "00:00:10" }
                };
            return new List<Client.StatisticsConfigurationDTO>
            {
                new()
                {
                    Id = simpleId, StatisticsItemId = itemId, Type = 0, CoursePointStart = start, CoursePointEnd = end,
                    MinDuration = "00:00:10",
                    RequiredCoursePoints = new() { CourseLayoutId = layoutId, CoursePointIds = points, Match = 1 },
                    IntermediateCoursePointIds = [points[0]]
                },
                new()
                {
                    Id = plainId, StatisticsItemId = itemId, Type = 0, CoursePointStart = start, CoursePointEnd = end,
                    RequiredCoursePoints = new() { CourseLayoutId = null, CoursePointIds = [] }
                },
                new() { Id = multiId, StatisticsItemId = itemId, Type = 1, ParentConfigId = simpleId, Repetitions = 3 }
            };
        });
        var distributed = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

        using (var first = new WebUiCacheTestHost(distributed, statistics))
        {
            var service = first.StatisticsAdministration(statistics);
            Assert.Equal(3, (await service.GetConfigurationsAsync()).Count);
            Assert.Single(await service.GetItemsAsync());
        }
        Assert.Equal(2, calls);

        // A fresh local cache must read the entries the first host wrote to L2.
        using var second = new WebUiCacheTestHost(distributed, statistics);
        var reader = second.StatisticsAdministration(statistics);
        var configurations = await reader.GetConfigurationsAsync();
        var items = await reader.GetItemsAsync();
        Assert.Equal(2, calls);

        var simple = Assert.Single(configurations, c => c.Id == simpleId);
        Assert.Equal(layoutId, simple.RequiredCoursePoints!.CourseLayoutId);
        Assert.Equal(points, simple.RequiredCoursePoints.CoursePointIds);
        Assert.Equal(VeloTime.Module.Statistics.Interface.Data.StatisticsRequiredPointsMatch.Any, simple.RequiredCoursePoints.Match);
        Assert.Equal(TimeSpan.FromSeconds(10), simple.MinDuration);
        Assert.Equal([points[0]], simple.IntermediateCoursePointIds);
        var plain = Assert.Single(configurations, c => c.Id == plainId);
        Assert.Null(plain.RequiredCoursePoints!.CourseLayoutId);
        Assert.Empty(plain.RequiredCoursePoints.CoursePointIds!);
        var multi = Assert.Single(configurations, c => c.Id == multiId);
        Assert.Null(multi.RequiredCoursePoints);
        Assert.Equal((simpleId, 3), (multi.ParentConfigId!.Value, multi.Repetitions!.Value));
        Assert.Equal(TimeSpan.FromSeconds(10), Assert.Single(items).MinDuration);

        // Callers get their own copies; mutating one must not poison the cached snapshot.
        ((Guid[])simple.RequiredCoursePoints.CoursePointIds!)[0] = Guid.Empty;
        Assert.Equal(points, (await reader.GetConfigurationsAsync()).Single(c => c.Id == simpleId).RequiredCoursePoints!.CoursePointIds);
    }

    [Fact]
    public async Task ConfigurationViews_ResolveNamesFromFacilitiesAndAreReadBackFromDistributedCache()
    {
        Guid itemId = Guid.NewGuid(), configId = Guid.NewGuid(), facilityId = Guid.NewGuid(), layoutId = Guid.NewGuid();
        Guid finish = Guid.NewGuid(), hundred = Guid.NewGuid();
        var statistics = PlatformServiceTests.TestProxy.Create<Client.IStatisticsClient>((_, _) => new List<Client.StatisticsConfigurationDTO>
        {
            new()
            {
                Id = configId, StatisticsItemId = itemId, Type = 0, CoursePointStart = finish, CoursePointEnd = finish,
                RequiredCoursePoints = new() { CourseLayoutId = layoutId, CoursePointIds = [hundred], Match = 0 }
            }
        });
        var facilityCalls = 0;
        var facilities = PlatformServiceTests.TestProxy.Create<VeloTime.Module.Facilities.Client.IFacilitiesClient>((method, _) =>
        {
            facilityCalls++;
            return method.Name switch
            {
                nameof(VeloTime.Module.Facilities.Client.IFacilitiesClient.ListFacilitiesAsync) => new List<VeloTime.Module.Facilities.Client.FacilityDTO>
                    { new() { Id = facilityId, Name = "Arena", TimeZone = "Europe/Oslo", Layouts = [layoutId] } },
                nameof(VeloTime.Module.Facilities.Client.IFacilitiesClient.ListFacilityLayoutsAsync) => new List<VeloTime.Module.Facilities.Client.CourseLayoutDTO>
                {
                    new()
                    {
                        Id = layoutId, FacilityId = facilityId, Segments =
                        [
                            new() { Id = Guid.NewGuid(), Order = 0, Length = 100, Start = new() { Id = finish, Name = "Finish" }, End = new() { Id = hundred, Name = "100 m" } },
                            new() { Id = Guid.NewGuid(), Order = 1, Length = 150, Start = new() { Id = hundred, Name = "100 m" }, End = new() { Id = finish, Name = "Finish" } }
                        ]
                    }
                },
                _ => throw new NotSupportedException(method.Name)
            };
        });
        var distributed = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

        using (var first = new WebUiCacheTestHost(distributed, statistics, facilities))
            Assert.Equal("Finish", Assert.Single(await first.StatisticsAdministration(statistics).GetConfigurationViewsAsync()).StartName);
        Assert.Equal(2, facilityCalls);

        // A fresh local cache reads the flat course references the first host wrote to L2.
        using var second = new WebUiCacheTestHost(distributed, statistics, facilities);
        var view = Assert.Single(await second.StatisticsAdministration(statistics).GetConfigurationViewsAsync());
        Assert.Equal(2, facilityCalls);
        Assert.Equal((facilityId, "Arena", layoutId, "Finish", "Finish"), (view.FacilityId!.Value, view.FacilityName!, view.CourseLayoutId!.Value, view.StartName!, view.EndName!));
        Assert.Equal("100 m", view.RequiredPointNames[hundred]);
    }
}

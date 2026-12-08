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
                    RequiredCoursePoints = new() { CourseLayoutId = layoutId, CoursePointIds = points, Match = 1 }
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
}

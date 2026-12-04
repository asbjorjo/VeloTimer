using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;
using StatsApi = VeloTime.Module.Statistics.Client;

namespace VeloTime.Platform.Test;

public sealed class StatisticsConfigurationVersionsTransportTests
{
    [Fact]
    public async Task BffMapsEveryVersionValueAndCallsStatisticsEachTime()
    {
        var configId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var start = Guid.NewGuid();
        var end = Guid.NewGuid();
        var required = Guid.NewGuid();
        var layout = Guid.NewGuid();
        var change = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var calls = 0;
        var statistics = Client(id =>
        {
            calls++;
            Assert.Equal(configId, id);
            return
            [
                Version(configId, itemId, null, change, start, end, version =>
                {
                    version.MaxDuration = "00:00:20";
                    version.CreatedAtUtc = change.AddDays(-5);
                }),
                Version(configId, itemId, change, null, start, end, version =>
                {
                    version.MaxDuration = "00:00:17.5";
                    version.ItemMinDuration = "00:00:05";
                    version.RequiredCoursePoints = new StatisticsRequiredCoursePoints { CourseLayoutId = layout, CoursePointIds = [required] };
                    version.CreatedAtUtc = change;
                })
            ];
        });
        using var host = new WebUiCacheTestHost(statistics, Timing());
        var service = new StatisticsAdministrationService(statistics, host.Cache, Timing(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<StatisticsAdministrationService>.Instance);

        var versions = await service.GetConfigurationVersionsAsync(configId);
        await service.GetConfigurationVersionsAsync(configId);

        Assert.Equal(2, calls);
        Assert.Equal(2, versions.Count);
        Assert.Null(versions[0].ValidFromUtc);
        Assert.Equal(change.UtcDateTime, versions[0].ValidToUtc);
        Assert.Equal(DateTimeKind.Utc, versions[0].ValidToUtc!.Value.Kind);
        Assert.Equal(TimeSpan.FromSeconds(20), versions[0].MaxDuration);
        Assert.Equal(change.AddDays(-5).UtcDateTime, versions[0].CreatedAtUtc);
        Assert.Null(versions[0].RequiredCoursePoints);
        Assert.Equal(change.UtcDateTime, versions[1].ValidFromUtc);
        Assert.Null(versions[1].ValidToUtc);
        Assert.Equal(TimeSpan.FromSeconds(17.5), versions[1].MaxDuration);
        Assert.Equal(TimeSpan.FromSeconds(5), versions[1].ItemMinDuration);
        Assert.Equal((start, end), (versions[1].CoursePointStart, versions[1].CoursePointEnd));
        Assert.Equal(layout, versions[1].RequiredCoursePoints!.CourseLayoutId);
        Assert.Equal([required], versions[1].RequiredCoursePoints!.CoursePointIds);
        Assert.Equal(250, versions[1].Distance);
        Assert.Equal(Contracts.StatisticsDistanceMode.Fixed, versions[1].DistanceMode);
    }

    [Fact]
    public async Task BffRejectsVersionsOfAnotherConfiguration()
    {
        var configId = Guid.NewGuid();
        var statistics = Client(_ => [Version(Guid.NewGuid(), Guid.NewGuid(), null, null, Guid.NewGuid(), Guid.NewGuid())]);
        using var host = new WebUiCacheTestHost(statistics, Timing());
        var service = new StatisticsAdministrationService(statistics, host.Cache, Timing(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<StatisticsAdministrationService>.Instance);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.GetConfigurationVersionsAsync(configId));
    }

    private static IStatisticsClient Client(Func<Guid, StatsApi.StatisticsConfigurationVersionDTO[]> list) =>
        PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, args) =>
        {
            Assert.Equal("ListStatisticsConfigurationVersionsAsync", method.Name);
            return (ICollection<StatsApi.StatisticsConfigurationVersionDTO>)list((Guid)args[0]!);
        });

    private static ITimingClient Timing() =>
        PlatformServiceTests.TestProxy.Create<ITimingClient>((method, _) => throw new InvalidOperationException(method.Name));

    private static StatsApi.StatisticsConfigurationVersionDTO Version(Guid configId, Guid itemId, DateTimeOffset? from,
        DateTimeOffset? to, Guid start, Guid end, Action<StatsApi.StatisticsConfigurationVersionDTO>? configure = null)
    {
        var version = new StatsApi.StatisticsConfigurationVersionDTO
        {
            Id = Guid.NewGuid(), StatisticsItemConfigId = configId, StatisticsItemId = itemId, ValidFromUtc = from, ValidToUtc = to,
            Distance = 250, DistanceMode = (int)Contracts.StatisticsDistanceMode.Fixed, CoursePointStart = start, CoursePointEnd = end
        };
        configure?.Invoke(version);
        return version;
    }
}

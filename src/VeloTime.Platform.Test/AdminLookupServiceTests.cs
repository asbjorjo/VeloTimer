using System.Net;
using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.Platform.Test;

public sealed class AdminLookupServiceTests
{
    [Fact]
    public async Task SearchTransponders_MatchesOwnerProfileNamesAndShowsCurrentOwner()
    {
        var transponderId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, args) => method.Name switch
        {
            "SearchOwnerProfilesAsync" => Equal("kari", args[0], new OwnerProfilePage { Profiles = [new() { UserId = ownerId, ProfileName = "Kari" }] }),
            "ResolveOwnerProfilesAsync" => (object)new List<OwnerProfileDTO> { new() { UserId = ownerId, ProfileName = "Kari" } },
            _ => throw new NotSupportedException(method.Name)
        });
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((method, args) =>
        {
            Assert.Equal("LookupTranspondersAsync", method.Name);
            Assert.Equal("kari", args[2]);
            Assert.Equal([ownerId], Assert.IsAssignableFrom<IEnumerable<Guid>>(args[4]));
            return new TransponderLookupPage
            {
                TotalCount = 11,
                Items = [new() { Id = transponderId, Label = "", SystemId = "106187718", DisplayCode = "HT-24422", Type = "MylapsProChip", CurrentOwnerId = ownerId, OwnerIds = [] }]
            };
        });
        using var host = new WebUiCacheTestHost(statistics, timing);
        var page = await new AdminLookupService(timing, statistics, host.Cache).SearchTranspondersAsync(" kari ");
        var option = Assert.Single(page.Items);
        Assert.Equal(new VeloTime.WebUI.Mud.Client.ViewModel.TransponderOption(transponderId, "", "HT-24422", "MylapsProChip", "Kari"), option);
        Assert.Equal(11, page.TotalCount);
        Assert.Equal("HT-24422 · MYLAPS ProChip · Kari", VeloTime.WebUI.Mud.Client.ViewModel.TransponderOptionText.Full(option));
    }

    [Fact]
    public async Task SearchTransponders_SkipsOwnerSearchForShortTextAndRequiresAdministrator()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, _) => throw new NotSupportedException(method.Name));
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((_, args) =>
        {
            Assert.Empty(Assert.IsAssignableFrom<IEnumerable<Guid>>(args[4]));
            return new TransponderLookupPage { TotalCount = 0, Items = [] };
        });
        using var host = new WebUiCacheTestHost(statistics, timing);
        var service = new AdminLookupService(timing, statistics, host.Cache);
        Assert.Empty((await service.SearchTranspondersAsync("H")).Items);
        host.Authentication.User = WebUiCacheTestHost.Principal(admin: false);
        await Assert.ThrowsAnyAsync<Exception>(() => service.SearchTranspondersAsync("H"));
    }

    [Fact]
    public async Task ResolveUserNames_ReturnsProfileNamesAndRejectsOversizedBatches()
    {
        var known = Guid.NewGuid();
        var unknown = Guid.NewGuid();
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((_, _) =>
            new List<OwnerProfileDTO> { new() { UserId = known, ProfileName = "Ada" } });
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((method, _) => throw new NotSupportedException(method.Name));
        using var host = new WebUiCacheTestHost(statistics, timing);
        var service = new AdminLookupService(timing, statistics, host.Cache);
        var names = await service.ResolveUserNamesAsync([known, unknown, known]);
        Assert.Equal([new(known, "Ada"), new(unknown, null)], names);
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.ResolveUserNamesAsync(Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
    }

    private static object Equal(string expected, object? actual, object result)
    {
        Assert.Equal(expected, actual);
        return result;
    }
}

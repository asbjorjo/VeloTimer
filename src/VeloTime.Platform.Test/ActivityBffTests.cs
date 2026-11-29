using System.Net;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Platform.Test;

public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task Activity_AnonymousBrowserBffRoundTripAndNoStore()
    {
        var facility = Guid.NewGuid();
        var from = new DateTimeOffset(2026, 11, 28, 23, 0, 0, TimeSpan.Zero);
        var expected = new Contracts.ActivitySummaryDTO(4, 3, 1, 12_500, TimeSpan.FromMinutes(2), from.AddHours(10));
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((method, args) =>
        {
            Assert.Equal(nameof(IStatisticsService.GetActivityAsync), method.Name);
            Assert.Equal(from, args[0]);
            Assert.Null(args[1]);
            Assert.Equal(facility, args[2]);
            return expected;
        });
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app, antiforgery: false);
        Assert.Equal(expected, await new StatisticsHttpService(client).GetActivityAsync(from.ToOffset(TimeSpan.FromHours(1)), null, facility));
        using var response = await client.GetAsync($"/api/statistics/activity?from={Uri.EscapeDataString(from.ToString("O"))}");
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("")]
    [InlineData("from=2026-11-29T00:00:00Z&facilityId=00000000-0000-0000-0000-000000000000")]
    [InlineData("from=2026-11-29T00:00:00Z&to=2026-11-28T00:00:00Z")]
    public async Task Activity_BffRejectsInvalidQueriesBeforeService(string query)
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) => throw new InvalidOperationException("must not call"));
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app, antiforgery: false);
        using var response = await client.GetAsync("/api/statistics/activity?" + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}

using System.Net;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Platform.Test;

public sealed partial class WebUiBffTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LapTotals_AnonymousBrowserBffRoundTripAndNoStore(bool atFacility)
    {
        Guid? facility = atFacility ? Guid.NewGuid() : null;
        var from = new DateTimeOffset(2026, 11, 29, 23, 0, 0, TimeSpan.Zero);
        var request = new Contracts.PublicLapTotalsRequest(facility, from, null, 10, Contracts.PublicLapTotalsMeasure.Distance);
        var expected = new Contracts.PublicLapTotalsDTO(true, Guid.NewGuid(),
            [new(1, "Long rider", 40, 10_000), new(2, "Short rider", 41, 9_500)]);
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((method, args) =>
        {
            Assert.Equal(nameof(IStatisticsService.GetLapTotalsAsync), method.Name);
            Assert.Equal(request, args[0]);
            return expected;
        });
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app, antiforgery: false);
        var actual = await new StatisticsHttpService(client).GetLapTotalsAsync(request with { From = from.ToOffset(TimeSpan.FromHours(1)) });
        Assert.Equal(expected.IsAvailable, actual.IsAvailable);
        Assert.Equal(expected.StatisticsItemId, actual.StatisticsItemId);
        Assert.Equal(expected.Rows, actual.Rows);
        using var response = await client.GetAsync($"/api/statistics/lap-totals?from={Uri.EscapeDataString(from.ToString("O"))}");
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("from=2026-11-29T00:00:00Z&facilityId=00000000-0000-0000-0000-000000000000")]
    [InlineData("from=2026-11-29T00:00:00Z&facilityId=")]
    [InlineData("from=2026-11-29")]
    [InlineData("from=2026-11-29T00:00:00Z&measure=count")]
    [InlineData("from=2026-11-29T00:00:00Z&limit=51")]
    [InlineData("from=2026-11-29T00:00:00Z&from=2026-11-29T00:00:00Z")]
    [InlineData("from=2026-11-29T00:00:00Z&itemId=00000000-0000-0000-0000-000000000001")]
    public async Task LapTotals_BffRejectsInvalidQueriesBeforeService(string query)
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) => throw new InvalidOperationException("must not call"));
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app, antiforgery: false);
        using var response = await client.GetAsync("/api/statistics/lap-totals?" + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task LapTotals_BffHidesUpstreamConflictDetails()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) =>
            throw new HttpRequestException("internal detail", null, HttpStatusCode.Conflict));
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app, antiforgery: false);
        using var response = await client.GetAsync("/api/statistics/lap-totals?from=2026-11-29T00:00:00Z");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.DoesNotContain("internal detail", await response.Content.ReadAsStringAsync());
    }
}

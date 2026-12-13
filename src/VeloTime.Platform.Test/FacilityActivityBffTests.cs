using System.Net;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Client;

namespace VeloTime.Platform.Test;

public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task FacilityActivity_BffPassesTheRangeAndZoneAndTheTransportReadsTheSeriesAndHeatmap()
    {
        var facility = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 12, 9, 23, 0, 0, TimeSpan.Zero);
        var statistics = PlatformServiceTests.TestProxy.Create<Contracts.IStatisticsClient>((method, args) => method.Name switch
        {
            nameof(Contracts.IStatisticsClient.GetFacilityActivityAsync) when (Guid)args[0]! == facility && (string)args[1]! == "week"
                && (int?)args[2] == 52 && (string)args[3]! == "Europe/Oslo" => new Contracts.FacilityActivitySeriesDTO
                {
                    FacilityId = facility, Bucket = "week", TimeZone = "Europe/Oslo", ActiveNow = 3, LastPassingAt = start.AddHours(9),
                    ActiveWindow = "00:02:00", AsOfUtc = start.AddHours(10),
                    Buckets = [new() { Start = start, Riders = 12, Sessions = 15, DistanceMetres = 340_000, RideTime = "1.02:30:00" }],
                    Previous = [new() { Start = start.AddDays(-7), Riders = 9, Sessions = 10, DistanceMetres = 250_000, RideTime = "20:00:00" }]
                },
            nameof(Contracts.IStatisticsClient.GetFacilityActivityHeatmapAsync) when (int?)args[1] == 8 => new Contracts.FacilityActivityHeatmapDTO
            {
                FacilityId = facility, TimeZone = "Europe/Oslo", Weeks = 8, From = start.AddDays(-56), To = start,
                Cells = [new() { DayOfWeek = 6, Hour = 18, AverageRiders = 4.5 }]
            },
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(statisticsClient: statistics);
        using var client = CreateClient(app);
        await client.GetAsync($"signin?role=user&grant={Uri.EscapeDataString($"timing.view|facility|{facility}")}");
        var transport = new FacilityActivityHttpService(client);

        var series = await transport.GetSeriesAsync(facility, "week", 52, "Europe/Oslo");
        Assert.Equal((3, TimeSpan.FromMinutes(2)), (series.ActiveNow, series.ActiveWindow));
        var bucket = Assert.Single(series.Buckets);
        Assert.Equal((start, 12, 15, 340_000d, new TimeSpan(1, 2, 30, 0)), (bucket.Start, bucket.Riders, bucket.Sessions, bucket.DistanceMetres, bucket.RideTime));
        Assert.Equal(9, Assert.Single(series.Previous).Riders);

        var heatmap = await transport.GetHeatmapAsync(facility, 8, "Europe/Oslo");
        Assert.Equal((6, 18, 4.5), Assert.Single(heatmap.Cells) is var cell ? (cell.DayOfWeek, cell.Hour, cell.AverageRiders) : default);

        using var response = await client.GetAsync($"api/admin/facilities/{facility}/activity?bucket=week&count=52&timeZone=Europe%2FOslo");
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task FacilityActivity_NeedsAFacilityPermissionBeforeCallingStatistics()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<Contracts.IStatisticsClient>((_, _) => throw new InvalidOperationException("must not call upstream"));
        await using var app = await CreateAppAsync(statisticsClient: statistics);
        var path = $"api/admin/facilities/{Guid.NewGuid()}/activity";
        using var anonymous = CreateClient(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        using var rider = CreateClient(app);
        await rider.GetAsync("signin?role=user");
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.GetAsync(path + "/heatmap")).StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)statistics).Calls);
    }
}

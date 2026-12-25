using System.Net;
using VeloTime.Module.Statistics.Interface;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Latest results and leaderboards: open to services in the cluster, a sign-in from outside.</summary>
public sealed class OutsideCallersTests
{
    [Theory]
    [InlineData("latest")]
    [InlineData("leaderboard")]
    public async Task FromOutsideNeedsASignIn(string read)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        var url = $"/api/statistics/public/facilities/{PublicStatisticsTestHost.Facility:D}/{read}?itemId={Guid.NewGuid():D}";

        // Info screens and the MCP server call the service directly, without a token.
        using var inside = PublicStatisticsDiscoveryTests.Anonymous(host);
        Assert.Equal(HttpStatusCode.OK, (await inside.GetAsync(url)).StatusCode);

        using var outside = PublicStatisticsDiscoveryTests.Anonymous(host);
        outside.DefaultRequestHeaders.Add(StatisticsCallers.OutsideHeader, "true");
        Assert.Equal(HttpStatusCode.Unauthorized, (await outside.GetAsync(url)).StatusCode);

        using var signedIn = PublicStatisticsDiscoveryTests.SignedIn(host);
        signedIn.DefaultRequestHeaders.Add(StatisticsCallers.OutsideHeader, "true");
        Assert.Equal(HttpStatusCode.OK, (await signedIn.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task TheFacilityLiveStreamFromOutsideNeedsASignIn()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        var url = $"/api/statistics/public/facilities/{PublicStatisticsTestHost.Facility:D}/live";
        using var outside = Outside(host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await outside.GetAsync(url)).StatusCode);

        // The WebUI's relay reads it as a service.
        using var inside = PublicStatisticsDiscoveryTests.Anonymous(host);
        using var stream = await inside.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
    }

    /// <summary>A free window gives a result's exact time away: halve it until the result drops out.</summary>
    [Fact]
    public async Task SignedOutVisitorsGetWholeRecentDaysAtTheFacilityOnly()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        var facility = PublicStatisticsTestHost.Facility;
        host.Visibility.TimeZones[facility] = "America/New_York";
        var today = Midnight("America/New_York", 0);
        var yesterday = Midnight("America/New_York", -1);
        var elsewhere = Midnight("Asia/Kolkata", 0);
        using var outside = Outside(host);
        using var inside = PublicStatisticsDiscoveryTests.Anonymous(host);
        using var signedIn = PublicStatisticsDiscoveryTests.SignedIn(host);
        signedIn.DefaultRequestHeaders.Add(StatisticsCallers.OutsideHeader, "true");

        foreach (var read in new[] { $"/api/statistics/best-results?facilityId={facility:D}",
            $"/api/statistics/public/facilities/{facility:D}/lap-totals?limit=5" })
        {
            foreach (var allowed in new[] { "", Window(today), Window(yesterday, today), Window(yesterday) })
                Assert.Equal(HttpStatusCode.OK, (await outside.GetAsync(read + allowed)).StatusCode);
            foreach (var refused in new[]
            {
                Window(today.AddMinutes(15)), Window(today.AddTicks(1)), Window(yesterday, today.AddHours(-1)), Window(elsewhere),
                Window(Midnight("America/New_York", -5), Midnight("America/New_York", -4)), Window(null, today)
            })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await outside.GetAsync(read + refused)).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await inside.GetAsync(read + refused)).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await signedIn.GetAsync(read + refused)).StatusCode);
            }
        }

        // Without a facility: a day at any visible facility.
        foreach (var read in new[] { "/api/statistics/best-results?sport=TrackCycling", "/api/statistics/public/lap-totals?limit=5" })
        {
            Assert.Equal(HttpStatusCode.OK, (await outside.GetAsync(read + Window(today))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await outside.GetAsync(read + Window(elsewhere))).StatusCode);
        }
    }

    private static HttpClient Outside(PublicStatisticsTestHost host)
    {
        var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        client.DefaultRequestHeaders.Add(StatisticsCallers.OutsideHeader, "true");
        return client;
    }

    private static DateTimeOffset Midnight(string timeZone, int days)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date.AddDays(days);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static string Window(DateTimeOffset? from, DateTimeOffset? to = null) =>
        (from is { } start ? $"&from={Uri.EscapeDataString(start.ToString("O"))}" : "") + (to is { } end ? $"&to={Uri.EscapeDataString(end.ToString("O"))}" : "");
}

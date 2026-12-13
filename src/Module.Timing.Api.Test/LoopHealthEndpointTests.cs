using VeloTime.TestSupport;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Timing.Storage;
using Assert = Xunit.Assert;

namespace VeloTime.Module.Timing.Api.Test;

public sealed class LoopHealthEndpointTests(TimingApiFactory factory) : IClassFixture<TimingApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("user")]
    [InlineData("facilities-admin")]
    [InlineData("statistics-admin")]
    public async Task LoopHealth_RequiresTimingRole(string role)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/timing/admin/loop-health")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/timing/admin/installations/{id}/loop-health")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/timing/admin/installations/{id}/loop-health/transponders")).StatusCode);
    }

    [Fact]
    public async Task Overview_ListsEveryLoopWithItsLatestStatusAndTrend()
    {
        var now = new DateTime(2026, 11, 28, 12, 2, 0, DateTimeKind.Utc);
        factory.Clock.UtcNow = now;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await TimingTestAgents.RegisterAsync(scope.ServiceProvider.GetRequiredService<TimingDbContext>(), "overview-agent");
            var status = scope.ServiceProvider.GetRequiredService<LoopStatusService>();
            await status.RecordAsync(new LoopStatusObservation("overview-agent", "start", now.AddMinutes(-7), 30));
            await status.RecordAsync(new LoopStatusObservation("overview-agent", "start", now.AddSeconds(-10), 12, TimeSynchronised: false));
            var installations = scope.ServiceProvider.GetRequiredService<InstallationService>();
            var installation = (await installations.GetInstallationForAgent("overview-agent"))!;
            await installations.CreateTimingPoint(installation, "finish");
        }
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/timing/admin/loop-health");
        var overview = (await response.Content.ReadFromJsonAsync<LoopHealthOverview>())!;

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var installationHealth = Assert.Single(overview.Installations);
        Assert.Equal(["finish", "start"], installationHealth.Loops.Select(l => l.LoopId));
        var finish = installationHealth.Loops[0];
        Assert.Null(finish.LastStatusAt);
        Assert.All(finish.NoiseTrend, Assert.Null);
        var start = installationHealth.Loops[1];
        Assert.Equal(new DateTimeOffset(now.AddSeconds(-10)), start.LastStatusAt);
        Assert.Equal(12, start.LatestNoise);
        Assert.False(start.TimeSynchronised);
        Assert.Equal(12, start.NoiseTrend.Count);
        Assert.Equal(12, start.NoiseTrend[^1]);
        Assert.Equal(30, start.NoiseTrend[^2]);
    }

    [Fact]
    public async Task Series_ValidatesTheRangeAndUnknownInstallations()
    {
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/timing/admin/installations/{id}/loop-health")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/timing/admin/installations/{id}/loop-health/transponders")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(
            $"/api/timing/admin/installations/{id}/loop-health?fromUtc=2026-11-28T12:00:00Z&toUtc=2026-11-28T11:00:00Z")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(
            $"/api/timing/admin/installations/{id}/loop-health?fromUtc=2026-01-01T00:00:00Z&toUtc=2026-11-28T00:00:00Z&bucket=5m")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(
            $"/api/timing/admin/installations/{id}/loop-health?bucket=2m")).StatusCode);
    }

    [Theory]
    [InlineData(1, 300)]
    [InlineData(48, 300)]
    [InlineData(49, 3600)]
    [InlineData(24 * 60, 3600)]
    [InlineData(24 * 61, 86400)]
    public void AutoBucket_PicksFiveMinutesThenHoursThenDays(int hours, int seconds) =>
        Assert.Equal(seconds, LoopHealthService.ResolveBucket("auto", TimeSpan.FromHours(hours)).TotalSeconds);

    [Fact]
    public void BucketOf_AlignsToTheEpoch()
    {
        var time = new DateTime(2026, 11, 28, 13, 47, 12, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 11, 28, 13, 45, 0, DateTimeKind.Utc), LoopHealthService.BucketOf(time, TimeSpan.FromMinutes(5)));
        Assert.Equal(new DateTime(2026, 11, 28, 13, 0, 0, DateTimeKind.Utc), LoopHealthService.BucketOf(time, TimeSpan.FromHours(1)));
        Assert.Equal(new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc), LoopHealthService.BucketOf(time, TimeSpan.FromDays(1)));
    }
}

extern alias FacilitiesClientAssembly;

using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Client = FacilitiesClientAssembly::VeloTime.Module.Facilities.Client;

namespace VeloTime.Module.Facilities.Api.Test;

/// <summary>
/// A slow Facilities must not hold public reads (info screens, Statistics' facility gate) for the client's whole
/// resilience budget once a snapshot is known: they fall back to it after <see cref="Client.FacilityVisibility.FallbackAfter"/>.
/// </summary>
public sealed class FacilityVisibilityFallbackTests
{
    private static readonly Guid Facility = Guid.Parse("7d0f3c3e-0b7a-4f53-9d43-2f5bbd9e3c11");

    [Fact]
    public async Task SlowFacilities_ServesTheLastKnownSnapshotWithinTheFallbackBound()
    {
        var handler = new VisibilityHandler();
        var lastKnown = new Client.FacilityVisibilityLastKnown();
        await using var services = Services();
        var cache = services.GetRequiredService<HybridCache>();

        var first = await Visibility(handler, cache, lastKnown).GetAsync();
        Assert.Contains(first.Facilities, f => f.FacilityId == Facility && f.Displays);

        // The cached snapshot expires (Facilities evicts it after a subscription change) and Facilities hangs.
        await cache.RemoveAsync(VeloTime.Module.Facilities.Interface.FacilitySubscriptionCacheKeys.Visibility);
        handler.Delay = TimeSpan.FromSeconds(30);
        var watch = Stopwatch.StartNew();
        var fallback = await Visibility(handler, cache, lastKnown).GetAsync();
        watch.Stop();

        Assert.Same(first, fallback);
        Assert.True(watch.Elapsed < Client.FacilityVisibility.FallbackAfter + TimeSpan.FromSeconds(3),
            $"Fell back after {watch.Elapsed}, expected about {Client.FacilityVisibility.FallbackAfter}.");
    }

    [Fact]
    public async Task SlowFacilities_WithoutAKnownSnapshot_WaitsForTheAnswer()
    {
        var handler = new VisibilityHandler { Delay = Client.FacilityVisibility.FallbackAfter + TimeSpan.FromSeconds(1) };
        await using var services = Services();

        var snapshot = await Visibility(handler, services.GetRequiredService<HybridCache>(), new())
            .GetAsync();

        Assert.Contains(snapshot.Facilities, f => f.FacilityId == Facility);
    }

    private static ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddHybridCache();
        return services.BuildServiceProvider();
    }

    private static Client.FacilityVisibility Visibility(HttpMessageHandler handler, HybridCache cache,
        Client.FacilityVisibilityLastKnown lastKnown) =>
        new(new Client.FacilitiesClient(new HttpClient(handler, disposeHandler: false) { BaseAddress = new("http://facilities.invalid/") }),
            cache, lastKnown);

    private sealed class VisibilityHandler : HttpMessageHandler
    {
        public TimeSpan Delay { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""{"facilities":[{"facilityId":"{{Facility}}","website":true,"displays":true,"liveTimingOff":false}]}""",
                    Encoding.UTF8, "application/json")
            };
        }
    }
}

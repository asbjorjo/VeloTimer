using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using VeloTime.TestSupport;
using VeloTime.WebUI.Mud.Caching;

namespace VeloTime.Platform.Test;

/// <summary>Output caching of the busy public reads (README "WebUI Backend for Frontend", "Output caching").</summary>
public sealed class PublicOutputCacheTests
{
    private static int ContentReads(DisplaySamples.FakeDisplaysApi api)
    {
        lock (api.Requests) return api.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/content", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Frames_for_many_screens_cost_one_displays_read()
    {
        var (app, api) = await DisplayScreenTests.App(outputCache: true);
        await using var _ = app;
        var client = app.GetTestClient();

        var first = await client.GetAsync("/bff/displays/sample/frame?page=0");
        var second = await client.GetAsync("/bff/displays/sample/frame?page=0");
        var otherPage = await client.GetAsync("/bff/displays/sample/frame?page=1");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(first.Headers.ETag, second.Headers.ETag);
        Assert.Equal(HttpStatusCode.OK, otherPage.StatusCode);
        // The page is part of the key: one read for page 0, one for page 1.
        Assert.Equal(2, ContentReads(api));
    }

    [Fact]
    public async Task Concurrent_screens_share_one_displays_read()
    {
        var (app, api) = await DisplayScreenTests.App(outputCache: true);
        await using var _ = app;
        var client = app.GetTestClient();
        using var reading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        api.Override = _ =>
        {
            reading.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return null;
        };

        // The other screens arrive while the first one's Displays read is still running.
        var first = Task.Run(() => client.GetAsync("/d/sample"));
        Assert.True(reading.Wait(TimeSpan.FromSeconds(30)));
        var others = Enumerable.Range(0, 19).Select(_ => Task.Run(() => client.GetAsync("/d/sample"))).ToArray();
        await Task.Delay(TimeSpan.FromSeconds(1));
        release.Set();
        var responses = await Task.WhenAll(others.Prepend(first));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1, ContentReads(api));
    }

    [Fact]
    public async Task Conditional_frame_requests_fill_the_cache_and_get_304_from_it()
    {
        var (app, api) = await DisplayScreenTests.App(outputCache: true);
        await using var _ = app;
        var client = app.GetTestClient();
        var etag = (await client.GetAsync("/bff/displays/sample/frame?page=0")).Headers.ETag!;
        // A second app: every kiosk sends If-None-Match, the cache starts empty.
        var (fresh, freshApi) = await DisplayScreenTests.App(outputCache: true);
        await using var __ = fresh;
        var kiosk = fresh.GetTestClient();

        using var filling = new HttpRequestMessage(HttpMethod.Get, "/bff/displays/sample/frame?page=0");
        filling.Headers.IfNoneMatch.Add(etag);
        var filled = await kiosk.SendAsync(filling);
        using var conditional = new HttpRequestMessage(HttpMethod.Get, "/bff/displays/sample/frame?page=0");
        conditional.Headers.IfNoneMatch.Add(etag);
        var notModified = await kiosk.SendAsync(conditional);

        // The filling request asks Displays for the full content (a 304 would never be stored) ...
        Assert.Equal(HttpStatusCode.OK, filled.StatusCode);
        lock (freshApi.Requests)
            Assert.DoesNotContain(freshApi.Requests, r => r.Headers.Contains("If-None-Match"));
        // ... and the next kiosk gets its 304 from the cache.
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Equal(1, ContentReads(freshApi));
        Assert.Equal(1, ContentReads(api));
    }

    [Fact]
    public async Task Without_output_caching_frames_still_ask_displays_conditionally()
    {
        var (app, api) = await DisplayScreenTests.App();
        await using var _ = app;
        var client = app.GetTestClient();
        var etag = (await client.GetAsync("/bff/displays/sample/frame?page=0")).Headers.ETag!;

        using var conditional = new HttpRequestMessage(HttpMethod.Get, "/bff/displays/sample/frame?page=0");
        conditional.Headers.IfNoneMatch.Add(etag);
        var notModified = await client.SendAsync(conditional);

        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        lock (api.Requests) Assert.Contains(api.Requests, r => r.Headers.Contains("If-None-Match"));
    }

    [Fact]
    public async Task Missing_screens_are_not_cached()
    {
        var (app, api) = await DisplayScreenTests.App(outputCache: true);
        await using var _ = app;
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/d/missing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/d/missing")).StatusCode);

        Assert.Equal(2, ContentReads(api));
    }

    [WebUiRedisFact]
    public async Task Replicas_share_screens_through_valkey()
    {
        var redis = await ConnectionMultiplexer.ConnectAsync(IntegrationEnvironment.Get("VELOTIME_TEST_REDIS")!);
        await using var connection = redis;
        // A slug of its own, so earlier runs' entries cannot answer this one.
        var slug = "sample-" + Guid.NewGuid().ToString("N")[..8];
        DisplaySamples.FakeDisplaysApi Api() => new(s => s == slug ? DisplaySamples.Content(DateTimeOffset.UtcNow, slug: slug) : null);
        void Valkey(IServiceCollection services)
        {
            services.AddSingleton<IConnectionMultiplexer>(redis);
            services.AddPublicOutputCache();
        }
        var (first, firstApi) = await DisplayScreenTests.App(Api(), outputCache: true, configure: Valkey);
        await using var _ = first;
        var (second, secondApi) = await DisplayScreenTests.App(Api(), outputCache: true, configure: Valkey);
        await using var __ = second;

        var filled = await first.GetTestClient().GetAsync($"/bff/displays/{slug}/frame?page=0");
        var shared = await second.GetTestClient().GetAsync($"/bff/displays/{slug}/frame?page=0");

        Assert.Equal(HttpStatusCode.OK, filled.StatusCode);
        Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
        Assert.Equal(await filled.Content.ReadAsStringAsync(), await shared.Content.ReadAsStringAsync());
        Assert.Equal(1, ContentReads(firstApi));
        Assert.Equal(0, ContentReads(secondApi));
        var keys = redis.GetServers()[0].Keys(pattern: PublicOutputCache.KeyPrefix + "*" + slug.ToUpperInvariant() + "*").ToArray();
        Assert.NotEmpty(keys);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public async Task Only_screens_share_responses_with_signed_in_visitors(bool sharedWithSignedIn, bool signedIn, bool cached)
    {
        var policy = new PublicOutputCachePolicy(TimeSpan.FromSeconds(15), sharedWithSignedIn);
        var http = new DefaultHttpContext();
        http.Request.Method = HttpMethods.Get;
        if (signedIn) http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "rider")], "Cookies"));
        var context = new OutputCacheContext { HttpContext = http };

        await ((IOutputCachePolicy)policy).CacheRequestAsync(context, default);

        Assert.True(context.EnableOutputCaching);
        Assert.Equal(cached, context.AllowCacheLookup);
        Assert.Equal(cached, context.AllowCacheStorage);
        Assert.Equal(TimeSpan.FromSeconds(15), context.ResponseExpirationTimeSpan);
        Assert.Equal(PublicOutputCache.Build, context.CacheVaryByRules.VaryByValues[PublicOutputCachePolicy.BuildKey]);
    }

    [Fact]
    public async Task Bearer_requests_and_writes_are_not_cached()
    {
        var policy = new PublicOutputCachePolicy(TimeSpan.FromSeconds(15), sharedWithSignedIn: true);
        var bearer = new DefaultHttpContext();
        bearer.Request.Method = HttpMethods.Get;
        bearer.Request.Headers.Authorization = "Bearer token";
        var post = new DefaultHttpContext();
        post.Request.Method = HttpMethods.Post;

        foreach (var http in new[] { bearer, post })
        {
            var context = new OutputCacheContext { HttpContext = http };
            await ((IOutputCachePolicy)policy).CacheRequestAsync(context, default);
            Assert.False(context.AllowCacheStorage);
            Assert.False(context.AllowCacheLookup);
        }
    }

    [Theory]
    [InlineData(200, false, true)]
    [InlineData(200, true, false)]
    [InlineData(304, false, false)]
    [InlineData(503, false, false)]
    public async Task Only_plain_200_responses_are_stored(int status, bool setsCookie, bool stored)
    {
        var policy = new PublicOutputCachePolicy(TimeSpan.FromSeconds(15), sharedWithSignedIn: false);
        var http = new DefaultHttpContext();
        http.Request.Method = HttpMethods.Get;
        var context = new OutputCacheContext { HttpContext = http };
        await ((IOutputCachePolicy)policy).CacheRequestAsync(context, default);
        http.Response.StatusCode = status;
        if (setsCookie) http.Response.Headers.SetCookie = "a=b";

        await ((IOutputCachePolicy)policy).ServeResponseAsync(context, default);

        Assert.Equal(stored, context.AllowCacheStorage);
    }

    [Fact]
    public async Task A_failing_store_is_skipped_for_a_while_then_tried_again()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var inner = new FailingStore();
        var store = new ResilientOutputCacheStore(inner, clock, NullLogger<ResilientOutputCacheStore>.Instance);

        Assert.Null(await store.GetAsync("key", default));
        Assert.True(store.Paused);
        Assert.Null(await store.GetAsync("key", default));
        await store.SetAsync("key", [1], null, TimeSpan.FromSeconds(10), default);
        Assert.Equal(1, inner.Calls);

        clock.Now += ResilientOutputCacheStore.Pause;
        inner.Fail = false;
        await store.SetAsync("key", [1], null, TimeSpan.FromSeconds(10), default);

        Assert.False(store.Paused);
        Assert.Equal([1], await store.GetAsync("key", default));
        Assert.Equal(3, inner.Calls);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FailingStore : IOutputCacheStore
    {
        private readonly Dictionary<string, byte[]> values = [];
        public bool Fail { get; set; } = true;
        public int Calls { get; private set; }

        public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail) throw new InvalidOperationException("Valkey is down.");
            return ValueTask.FromResult(values.GetValueOrDefault(key));
        }

        public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail) throw new InvalidOperationException("Valkey is down.");
            values[key] = value;
            return ValueTask.CompletedTask;
        }
    }
}

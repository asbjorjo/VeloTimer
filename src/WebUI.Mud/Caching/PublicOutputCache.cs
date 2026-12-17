using System.Reflection;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.OutputCaching.StackExchangeRedis;
using Microsoft.Extensions.Primitives;
using StackExchange.Redis;

namespace VeloTime.WebUI.Mud.Caching;

/// <summary>
/// Output caching for the busy public reads (README "WebUI Backend for Frontend", "Output caching"): info screens and
/// the anonymous BFF statistics and facility reads. Responses live in the shared Valkey cache, so every WebUI replica
/// reuses them, and the middleware runs concurrent misses for one key once. Only whole responses that are the same for
/// every anonymous visitor are cached; Blazor pages vary by cookies and are never cached.
/// </summary>
public static class PublicOutputCache
{
    /// <summary>Info screen documents, frames and content JSON: anonymous kiosks, the same for every viewer.</summary>
    public const string Displays = "public-displays";
    /// <summary>Info screen images: immutable by id.</summary>
    public const string DisplayAssets = "public-display-assets";
    /// <summary>Statistics that move with track traffic (today's results, lap totals, activity).</summary>
    public const string LiveStatistics = "public-live-statistics";
    /// <summary>Statistics that change rarely (Hall of Fame, discovery).</summary>
    public const string Statistics = "public-statistics";
    /// <summary>Facilities, layouts and maps.</summary>
    public const string Facilities = "public-facilities";

    internal static readonly TimeSpan DisplaysDuration = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan DisplayAssetsDuration = TimeSpan.FromMinutes(10);
    /// <summary>Matches Statistics' own reuse of open-window totals (Statistics:PublicLiveTotalsCacheSeconds).</summary>
    internal static readonly TimeSpan LiveStatisticsDuration = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan StatisticsDuration = TimeSpan.FromSeconds(60);
    internal static readonly TimeSpan FacilitiesDuration = TimeSpan.FromSeconds(60);

    /// <summary>Valkey key prefix of every cached response.</summary>
    internal const string KeyPrefix = "velotime:webui:output:";

    /// <summary>
    /// Changes with every WebUI build, and is part of every cache key: during a rollout the old and new release share
    /// Valkey, and neither may serve the other's markup or JSON.
    /// </summary>
    internal static readonly string Build =
        typeof(PublicOutputCache).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(PublicOutputCache).Assembly.ManifestModule.ModuleVersionId.ToString();

    /// <summary>Registers the policies and the Valkey store (the <c>cache</c> connection that
    /// <see cref="Microsoft.Extensions.Hosting.HostingExtensions.AddModuleCache"/> opens).</summary>
    public static IServiceCollection AddPublicOutputCache(this IServiceCollection services)
    {
        services.AddOutputCache(AddPolicies);
        services.AddStackExchangeRedisOutputCache(options => options.InstanceName = KeyPrefix);
        services.AddOptions<RedisOutputCacheOptions>()
            .Configure<IServiceProvider>((options, provider) => options.ConnectionMultiplexerFactory =
                () => Task.FromResult(provider.GetRequiredService<IConnectionMultiplexer>()));

        // Wrap whichever store was registered last (the Valkey one) so an outage costs a cache miss, not a wait.
        var registered = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(IOutputCacheStore))
            ?? throw new InvalidOperationException("No output cache store is registered.");
        services.RemoveAll<IOutputCacheStore>();
        services.AddSingleton<IOutputCacheStore>(provider => new ResilientOutputCacheStore(
            Create(provider, registered),
            provider.GetService<TimeProvider>() ?? TimeProvider.System,
            provider.GetRequiredService<ILogger<ResilientOutputCacheStore>>()));
        return services;
    }

    /// <summary>The named policies, without a store (tests use the in-memory one).</summary>
    internal static void AddPolicies(OutputCacheOptions options)
    {
        options.AddPolicy(Displays, new PublicOutputCachePolicy(DisplaysDuration, sharedWithSignedIn: true));
        options.AddPolicy(DisplayAssets, new PublicOutputCachePolicy(DisplayAssetsDuration, sharedWithSignedIn: true));
        options.AddPolicy(LiveStatistics, new PublicOutputCachePolicy(LiveStatisticsDuration, sharedWithSignedIn: false));
        options.AddPolicy(Statistics, new PublicOutputCachePolicy(StatisticsDuration, sharedWithSignedIn: false));
        options.AddPolicy(Facilities, new PublicOutputCachePolicy(FacilitiesDuration, sharedWithSignedIn: false));
    }

    /// <summary>
    /// True when the output cache may store this request's response. Handlers that forward a conditional request
    /// upstream then ask for the full response instead: a 304 is never stored, so a cache filled only by kiosks that
    /// all send If-None-Match would stay empty. The middleware answers later conditional requests from the cache.
    /// </summary>
    internal static bool StoresResponse(HttpContext http) =>
        http.Features.Get<IOutputCacheFeature>()?.Context is { EnableOutputCaching: true, AllowCacheStorage: true };

    private static IOutputCacheStore Create(IServiceProvider provider, ServiceDescriptor descriptor) => descriptor switch
    {
        { ImplementationInstance: IOutputCacheStore instance } => instance,
        { ImplementationFactory: { } factory } => (IOutputCacheStore)factory(provider),
        { ImplementationType: { } type } => (IOutputCacheStore)ActivatorUtilities.CreateInstance(provider, type),
        _ => throw new InvalidOperationException("The output cache store registration cannot be wrapped.")
    };

    private static void RemoveAll<T>(this IServiceCollection services)
    {
        for (var i = services.Count - 1; i >= 0; i--)
            if (services[i].ServiceType == typeof(T)) services.RemoveAt(i);
    }
}

/// <summary>
/// The default output cache rules (GET or HEAD, 200 only, no Set-Cookie, all query values in the key) with a fixed
/// lifetime and the build in the key. Signed-in requests are cached only where <c>sharedWithSignedIn</c> says the
/// response never depends on the viewer (info screens skip the viewer's grants); elsewhere a signed-in visitor may see
/// facilities that anonymous visitors do not, so only anonymous requests read or fill the cache.
/// </summary>
internal sealed class PublicOutputCachePolicy(TimeSpan duration, bool sharedWithSignedIn) : IOutputCachePolicy
{
    internal const string BuildKey = "build";

    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellationToken)
    {
        var request = context.HttpContext.Request;
        var attempt = (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            && StringValues.IsNullOrEmpty(request.Headers.Authorization)
            && (sharedWithSignedIn || context.HttpContext.User.Identity?.IsAuthenticated != true);
        context.EnableOutputCaching = true;
        context.AllowCacheLookup = attempt;
        context.AllowCacheStorage = attempt;
        context.AllowLocking = true;
        context.ResponseExpirationTimeSpan = duration;
        context.CacheVaryByRules.QueryKeys = "*";
        context.CacheVaryByRules.VaryByValues[BuildKey] = PublicOutputCache.Build;
        return ValueTask.CompletedTask;
    }

    public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellationToken)
    {
        var response = context.HttpContext.Response;
        if (response.StatusCode != StatusCodes.Status200OK || !StringValues.IsNullOrEmpty(response.Headers.SetCookie))
            context.AllowCacheStorage = false;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Keeps public pages fast when Valkey is slow or down: a read waits at most <see cref="ReadTimeout"/>, and after a
/// failure the store is skipped for <see cref="Pause"/> (every request then runs uncached, as before output caching).
/// </summary>
internal sealed class ResilientOutputCacheStore(IOutputCacheStore inner, TimeProvider time, ILogger<ResilientOutputCacheStore> logger)
    : IOutputCacheStore
{
    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);
    private long pausedUntilTicks;

    internal bool Paused => time.GetUtcNow().UtcTicks < Interlocked.Read(ref pausedUntilTicks);

    public async ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
    {
        if (Paused) return null;
        try { return await inner.GetAsync(key, cancellationToken).AsTask().WaitAsync(ReadTimeout, time, cancellationToken); }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            Fail(e);
            return null;
        }
    }

    public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
    {
        if (Paused) return;
        try { await inner.SetAsync(key, value, tags, validFor, cancellationToken); }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested) { Fail(e); }
    }

    public async ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
    {
        try { await inner.EvictByTagAsync(tag, cancellationToken); }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested) { Fail(e); }
    }

    private void Fail(Exception e)
    {
        var until = time.GetUtcNow().Add(Pause).UtcTicks;
        var previous = Interlocked.Exchange(ref pausedUntilTicks, until);
        // Log once per pause, not once per request.
        if (previous < time.GetUtcNow().UtcTicks)
            logger.LogWarning(e, "Output cache store failed; serving public pages uncached for {Pause}.", Pause);
    }
}

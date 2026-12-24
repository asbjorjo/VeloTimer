using System.Reflection;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Primitives;
using StackExchange.Redis;
using ZiggyCreatures.Caching.Fusion;
using ZiggyCreatures.Caching.Fusion.Backplane.StackExchangeRedis;

namespace VeloTime.WebUI.Mud.Caching;

/// <summary>
/// Output caching for the busy public reads (README "WebUI Backend for Frontend", "Output caching"): info screens and
/// the anonymous BFF statistics and facility reads. Responses live in FusionCache (memory plus the shared Valkey, the
/// HybridCache stack the modules use), so every WebUI replica reuses them, and the middleware runs concurrent misses
/// for one key once. Only whole responses that are the same for every anonymous visitor are cached; Blazor pages vary
/// by cookies and are never cached.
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

    /// <summary>The FusionCache instance (HybridCache stack: memory, Valkey, backplane) that stores responses.</summary>
    internal const string CacheName = "WebUiOutputCache";
    /// <summary>Longest wait on Valkey for one read or write before the response runs uncached.</summary>
    internal static readonly TimeSpan ValkeyTimeout = TimeSpan.FromSeconds(1);
    /// <summary>After a Valkey failure, how long the cache uses only its memory level.</summary>
    internal static readonly TimeSpan ValkeyPause = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Registers the policies and the store: a FusionCache instance of its own on the same Valkey and backplane as
    /// <see cref="Microsoft.Extensions.Hosting.HostingExtensions.AddModuleCache"/>, so it does not take the module
    /// cache's one-minute memory default, and a slow or failing Valkey costs at most one timeout before the circuit
    /// breaker keeps requests on the memory level.
    /// </summary>
    public static IServiceCollection AddPublicOutputCache(this IServiceCollection services)
    {
        services.AddFusionCache(CacheName)
            .WithOptions(options =>
            {
                options.CacheKeyPrefix = KeyPrefix;
                options.DistributedCacheCircuitBreakerDuration = ValkeyPause;
                options.BackplaneCircuitBreakerDuration = ValkeyPause;
            })
            .WithDefaultEntryOptions(new FusionCacheEntryOptions
            {
                DistributedCacheSoftTimeout = ValkeyTimeout,
                DistributedCacheHardTimeout = ValkeyTimeout,
                // The response is already on its way: storing it never holds the request.
                AllowBackgroundDistributedCacheOperations = true,
                AllowBackgroundBackplaneOperations = true,
            })
            .WithSerializer(Microsoft.Extensions.Hosting.HostingExtensions.CreateModuleCacheSerializer())
            .WithRegisteredDistributedCache()
            .WithBackplane(provider => new RedisBackplane(
                new RedisBackplaneOptions { Configuration = provider.GetRequiredService<IConnectionMultiplexer>().Configuration },
                provider.GetRequiredService<ILogger<RedisBackplane>>()));
        services.AddFusionOutputCache(options => options.CacheName = CacheName);
        services.AddOutputCache(AddPolicies);
        return services;
    }

    /// <summary>The named policies, without a store (tests use the in-memory one).</summary>
    internal static void AddPolicies(OutputCacheOptions options)
    {
        // Routes ignore letter case but slugs do not: /d/LOBBY is not the screen stored for /d/lobby.
        options.UseCaseSensitivePaths = true;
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

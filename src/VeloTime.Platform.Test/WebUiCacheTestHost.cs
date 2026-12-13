using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VeloTime.Module.Common;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Services;
using ZiggyCreatures.Caching.Fusion;
using VeloTime.TestSupport;
using VeloTime.Module.Access.Interface;

namespace VeloTime.Platform.Test;

/// <summary>Real cache adapter and independently owned factory scopes, also used by legacy service tests.</summary>
internal sealed class WebUiCacheTestHost : IDisposable
{
    private readonly IHost host;
    internal WebUiCache Cache => host.Services.GetRequiredService<WebUiCache>();
    internal IServiceProvider Services => host.Services;
    internal MutableAuthenticationState Authentication { get; } = new();
    internal HttpContextAccessor Http { get; } = new();

    internal WebUiCacheTestHost(params object[] clients) : this((string?)null, clients) { }

    internal WebUiCacheTestHost(string? redis, params object[] clients) : this(redis, null, clients) { }

    /// <summary>Uses the production serializer over <paramref name="distributed"/> as L2, so hosts sharing it read each other's entries.</summary>
    internal WebUiCacheTestHost(Microsoft.Extensions.Caching.Distributed.IDistributedCache distributed, params object[] clients)
        : this(null, distributed, clients) { }

    private WebUiCacheTestHost(string? redis, Microsoft.Extensions.Caching.Distributed.IDistributedCache? distributed, object[] clients)
    {
        var builder = Host.CreateApplicationBuilder();
        if (distributed is not null)
        {
            builder.Services.AddMemoryCache();
            builder.Services.AddFusionCache()
                .WithSerializer(Microsoft.Extensions.Hosting.HostingExtensions.CreateModuleCacheSerializer())
                .WithDistributedCache(distributed)
                .AsHybridCache();
            builder.Services.AddSingleton<FusionCacheCircuitBreakerState>();
            builder.Services.AddSingleton<ICacheInvalidationOperations, FusionCacheInvalidationOperations>();
        }
        else if (redis is not null)
        {
            builder.Configuration["ConnectionStrings:cache"] = redis;
            builder.AddModuleCache();
        }
        else
        {
            builder.Services.AddMemoryCache();
            builder.Services.AddFusionCache().AsHybridCache();
            builder.Services.AddSingleton<FusionCacheCircuitBreakerState>();
            builder.Services.AddSingleton<ICacheInvalidationOperations, FusionCacheInvalidationOperations>();
        }
        Register(builder.Services);
        builder.Services.AddSingleton<IHttpContextAccessor>(Http);
        builder.Services.AddSingleton<AuthenticationStateProvider>(Authentication);
        foreach (var client in clients)
            foreach (var contract in client.GetType().GetInterfaces().Where(type =>
                         type.Name.EndsWith("Client") && type.Name.StartsWith("I")))
                builder.Services.AddSingleton(contract, client);
        host = builder.Build();
        Authentication.User = Principal();
    }

    internal StatisticsAdministrationService StatisticsAdministration(VeloTime.Module.Statistics.Client.IStatisticsClient statistics) =>
        new(statistics, Cache,
            PlatformServiceTests.TestProxy.Create<VeloTime.Module.Timing.Client.ITimingClient>((_, _) => throw new NotSupportedException()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<StatisticsAdministrationService>.Instance);

    internal static void Register(IServiceCollection services)
    {
        services.AddLogging();
        services.AddAdministrationAuthorization();
        services.UseLegacyTestAccess();
        services.AddHttpContextAccessor();
        services.AddScoped<AuthenticationStateProvider, MutableAuthenticationState>();
        services.AddSingleton<WebUiCacheFactoryContext>();
        services.AddScoped<WebUiCache>();
        services.AddScoped<IDisplayPreferenceService, DisplayPreferenceService>();
        services.AddScoped<IHomeFacilityService, HomeFacilityService>();
        services.AddScoped<IAdminFacilityService, AdminFacilityService>();
        services.AddScoped<IFacilityActivityService, FacilityActivityService>();
        services.AddScoped<ILanguagePreferenceService, LanguagePreferenceService>();
    }

    internal static ClaimsPrincipal Principal(string? issuer = "https://issuer.test", string? subject = "rider",
        string? session = "session", bool admin = true)
    {
        List<Claim> claims = [];
        if (issuer is not null) claims.Add(new("iss", issuer));
        if (subject is not null) claims.Add(new("sub", subject));
        if (session is not null) claims.Add(new("sid", session));
        if (admin) claims.Add(new(LegacyTestAccess.PermissionClaimType, LegacyTestAccess.GlobalPermission));
        return new(new ClaimsIdentity(claims, "test"));
    }

    /// <summary>
    /// The same user as the WebAssembly client sees it: the server's Access snapshot arrives as
    /// <see cref="AccessClaims"/>, which the client policies read instead of the former permission claims.
    /// </summary>
    internal static ClaimsPrincipal ClientPrincipal(string? issuer = "https://issuer.test", string? subject = "rider",
        string? session = "session", bool admin = true)
    {
        List<Claim> claims = [.. Principal(issuer, subject, session, admin: false).Claims];
        if (admin) claims.AddRange(AccessClaims.ToClaims(new AccessSnapshotDTO { PlatformAdministrator = true }));
        return new(new ClaimsIdentity(claims, "test"));
    }

    public void Dispose() => host.Dispose();

    internal sealed class MutableAuthenticationState : AuthenticationStateProvider
    {
        internal ClaimsPrincipal User { get; set; } = new(new ClaimsIdentity());
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(User));
    }
}

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Polly.Timeout;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.WebUI.Mud.Access;

namespace VeloTime.Platform.Test;

/// <summary>
/// A slow or unreachable Access must not fail the caller's request (a public info screen crashed in production when
/// the WebUI's claims transformation waited 10 s for an Access connection and the resilience timeout escaped).
/// </summary>
public class AccessSnapshotResilienceTests
{
    private static readonly Guid UserId = Guid.Parse("5b0a2a0e-0f43-4b59-9c55-1b7f3f4e2d11");
    private static readonly AccessPermissionEntry Grant = new(AccessPermissions.TimingManage, AccessObjectTypes.Platform, null);

    [Fact]
    public async Task AccessSnapshotHttp_TurnsResilienceRejectionsIntoTransientUnavailable()
    {
        using var client = new HttpClient(new ThrowingHandler(new TimeoutRejectedException("attempt timeout")))
        {
            BaseAddress = new Uri("http://access.invalid")
        };

        var exception = await Assert.ThrowsAsync<AccessSnapshotUnavailableException>(() =>
            AccessSnapshotHttp.LoadAsync(client, new AuthenticationHeaderValue("Bearer", "token"), UserId, CancellationToken.None));

        Assert.True(exception.Transient);
        Assert.IsType<TimeoutRejectedException>(exception.InnerException);
    }

    [Fact]
    public async Task AccessSnapshotHttp_LetsTheCallersCancellationThrough()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var client = new HttpClient(new ThrowingHandler(new TaskCanceledException())) { BaseAddress = new Uri("http://access.invalid") };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AccessSnapshotHttp.LoadAsync(client, new AuthenticationHeaderValue("Bearer", "token"), UserId, cancelled.Token));
    }

    [Fact]
    public async Task Resolver_StalledAccess_AnswersWithinTheBudgetAndBacksOff()
    {
        var source = new ScriptedSource { Stall = true };
        using var provider = Services(source);

        var watch = Stopwatch.StartNew();
        var first = await Resolve(provider);
        watch.Stop();
        var second = await Resolve(provider);

        Assert.Empty(first.Permissions);
        Assert.Empty(second.Permissions);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, AccessSnapshotResolver.LoadBudget + TimeSpan.FromSeconds(5));
        // The second request skipped Access instead of waiting another budget.
        Assert.Equal(1, source.Calls);
    }

    [Fact]
    public async Task Resolver_AccessFails_UsesTheUsersLastGoodGrants()
    {
        var source = new ScriptedSource();
        using var provider = Services(source);
        Assert.Contains((await Resolve(provider)).Permissions, p => p.Permission == Grant.Permission);

        provider.GetRequiredService<IMemoryCache>().Remove(AccessCacheKeys.Snapshot(UserId));
        source.Fail = true;
        var degraded = await Resolve(provider);

        Assert.Equal(2, source.Calls);
        Assert.Contains(degraded.Permissions, p => p.Permission == Grant.Permission);
    }

    [Fact]
    public async Task Resolver_AccessRefusesTheUser_StartsNoBackoff()
    {
        var source = new ScriptedSource { Refuse = true };
        using var provider = Services(source);

        await Resolve(provider);
        await Resolve(provider);

        Assert.Equal(2, source.Calls);
    }

    [Fact]
    public async Task ClaimsTransformation_SkipsAccessOnEndpointsThatNeverUseGrants()
    {
        var source = new ScriptedSource { Stall = true };
        using var provider = Services(source);
        var http = new DefaultHttpContext { RequestServices = provider };
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(SkipAccessClaimsMetadata.Instance), "display"));
        provider.GetRequiredService<IHttpContextAccessor>().HttpContext = http;

        var principal = User();
        var transformed = await provider.GetRequiredService<IClaimsTransformation>().TransformAsync(principal);

        Assert.Same(principal, transformed);
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public async Task ClaimsTransformation_ResolverFailure_CarriesOnWithoutGrants()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton<IAccessSnapshotResolver, ThrowingResolver>();
        services.AddTransient<IClaimsTransformation, AccessClaimsTransformation>();
        using var provider = services.BuildServiceProvider();

        var transformed = await provider.GetRequiredService<IClaimsTransformation>().TransformAsync(User());

        Assert.True(transformed.Identity!.IsAuthenticated);
        Assert.DoesNotContain(transformed.Claims, c => c.Type == AccessClaims.ClaimType && c.Value.Contains(Grant.Permission));
    }

    private static ClaimsPrincipal User() => new(new ClaimsIdentity([new Claim("sub", UserId.ToString())], "cookie"));

    private static async Task<AccessSnapshotDTO> Resolve(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccessSnapshotResolver>().GetAsync(User(), CancellationToken.None);
    }

    private static ServiceProvider Services(IAccessSnapshotSource source)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdministrationAuthorization();
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IAccessSnapshotSource)).ToList()) services.Remove(descriptor);
        services.AddSingleton(source);
        services.AddTransient<IClaimsTransformation, AccessClaimsTransformation>();
        return services.BuildServiceProvider();
    }

    private sealed class ScriptedSource : IAccessSnapshotSource
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public bool Stall { get; set; }
        public bool Fail { get; set; }
        public bool Refuse { get; set; }

        public async Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            if (Stall) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (Fail) throw new AccessSnapshotUnavailableException("Access answered 503.", transient: true);
            if (Refuse) throw new AccessSnapshotUnavailableException("Access answered 401.");
            return new AccessSnapshotDTO { UserId = UserId, Permissions = [Grant] };
        }
    }

    private sealed class ThrowingResolver : IAccessSnapshotResolver
    {
        public Task<AccessSnapshotDTO> GetAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Keycloak token refresh blew up.");
    }

    private sealed class ThrowingHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(exception);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;

namespace VeloTime.Module.Common;

/// <summary>
/// Named administration policies (docs/access-control-plan.md). Each policy is a permission check over the caller's
/// Access snapshot: grants stored by the Access service plus the break-glass <c>velotime-admin</c> and service-client
/// realm roles. APIs check permissions, never roles; <see cref="AccessPolicies"/> holds the shared table.
/// </summary>
public static class AdministrationAuthorization
{
    /// <summary>
    /// Registers the shared policies and the snapshot resolver. Hosts without a bearer token to forward (the WebUI)
    /// replace <see cref="IAccessSnapshotSource"/>; tests replace it with a fake.
    /// </summary>
    public static IServiceCollection AddAdministrationAuthorization(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.TryAddScoped<IAccessSnapshotResolver, AccessSnapshotResolver>();
        services.AddHttpClient(HttpAccessSnapshotSource.ClientName,
            static client => client.BaseAddress = new Uri("https+http://module-access-api"));
        services.TryAddScoped<IAccessSnapshotSource, HttpAccessSnapshotSource>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthorizationHandler, AccessAuthorizationHandler>());
        var builder = services.AddAuthorizationBuilder();
        foreach (var policy in AccessPolicies.All)
            builder.AddPolicy(policy.Name, p => p.RequireAuthenticatedUser().AddRequirements(new AccessPolicyRequirement(policy)));
        return services;
    }

    /// <summary>A resource check: <c>AuthorizeAsync(user, AccessScope.Facility(id), AdministrationAuthorization.Permission(...))</c>.</summary>
    public static IAuthorizationRequirement Permission(string permission) => new AccessPermissionRequirement(permission);

    /// <summary>The caller's user id from the validated <c>sub</c> claim, or null.</summary>
    public static Guid? UserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue("sub") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id != Guid.Empty
            ? id : null;

    /// <summary>The Keycloak realm roles in the caller's <c>realm_access</c> claim.</summary>
    public static IEnumerable<string> RealmRoles(ClaimsPrincipal principal)
    {
        foreach (var identity in principal.Identities.Where(identity => identity.IsAuthenticated))
        foreach (var claim in identity.FindAll("realm_access"))
        {
            List<string> roles = [];
            try
            {
                using var document = JsonDocument.Parse(claim.Value);
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("roles", out var array) && array.ValueKind == JsonValueKind.Array)
                    roles.AddRange(array.EnumerateArray().Where(role => role.ValueKind == JsonValueKind.String)
                        .Select(role => role.GetString()!).Where(role => role.Length > 0));
            }
            catch (JsonException)
            {
            }
            foreach (var role in roles) yield return role;
        }
    }

    /// <summary>
    /// The part of a snapshot that comes from the token alone: <c>velotime-admin</c> makes a platform admin and
    /// service-client roles map to their platform permissions. No call to Access is needed for these.
    /// </summary>
    public static AccessSnapshotDTO RealmSnapshot(ClaimsPrincipal principal)
    {
        var snapshot = AccessSnapshotDTO.Empty(UserId(principal) ?? Guid.Empty);
        foreach (var role in RealmRoles(principal))
        {
            if (role == AccessRealmRoles.PlatformAdministrator) snapshot.PlatformAdministrator = true;
            if (AccessRealmRoles.ServicePermissions.TryGetValue(role, out var permissions))
                snapshot.Merge(new AccessSnapshotDTO
                {
                    Permissions = permissions.Select(permission => new AccessPermissionEntry(permission, AccessObjectTypes.Platform, null)).ToList()
                });
        }
        return snapshot;
    }

    /// <summary>
    /// Whether the token belongs to a Keycloak service account (no human grants to look up): its username says so, or
    /// it holds a service-client realm role. Service clients that sign in with their pod's token keep only the
    /// service_account and velotime scopes, so their tokens carry no <c>preferred_username</c>; only service accounts
    /// are given the service roles.
    /// </summary>
    public static bool IsServiceAccount(ClaimsPrincipal principal) =>
        principal.FindFirstValue("preferred_username")?.StartsWith("service-account-", StringComparison.Ordinal) == true
        || RealmRoles(principal).Any(AccessRealmRoles.ServicePermissions.ContainsKey);
}

public sealed class AccessPolicyRequirement(AccessPolicyDefinition policy) : IAuthorizationRequirement
{
    public AccessPolicyDefinition Policy { get; } = policy;
}

public sealed class AccessPermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>Evaluates named policies and resource checks (resource = <see cref="AccessScope"/>) against the caller's snapshot.</summary>
public sealed class AccessAuthorizationHandler(IAccessSnapshotResolver resolver) : IAuthorizationHandler
{
    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        var pending = context.PendingRequirements.Where(r => r is AccessPolicyRequirement or AccessPermissionRequirement).ToList();
        if (pending.Count == 0 || context.User.Identity?.IsAuthenticated != true) return;
        var snapshot = await resolver.GetAsync(context.User, CancellationToken.None);
        foreach (var requirement in pending)
        {
            var satisfied = requirement switch
            {
                AccessPolicyRequirement policy => policy.Policy.IsSatisfiedBy(snapshot),
                AccessPermissionRequirement permission when context.Resource is AccessScope scope => snapshot.Has(permission.Permission, scope),
                AccessPermissionRequirement permission => snapshot.Has(permission.Permission, AccessScope.Platform),
                _ => false
            };
            if (satisfied) context.Succeed(requirement);
        }
    }
}

public interface IAccessSnapshotResolver
{
    /// <summary>The caller's effective permissions: realm roles merged with their Access grants.</summary>
    Task<AccessSnapshotDTO> GetAsync(ClaimsPrincipal user, CancellationToken cancellationToken);

    /// <summary>
    /// Like <see cref="GetAsync"/>, but ignores the answer this request already got, for long-lived requests (live
    /// streams) that re-check grants while they run. The shared 30-second cache still applies.
    /// </summary>
    Task<AccessSnapshotDTO> RecheckAsync(ClaimsPrincipal user, CancellationToken cancellationToken) => GetAsync(user, cancellationToken);
}

/// <summary>Loads a user's grant snapshot from Access. The resolver caches the result per user.</summary>
public interface IAccessSnapshotSource
{
    Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken);

    /// <summary>False for sources whose answer depends on more than the user id (test fakes); the resolver then never caches.</summary>
    bool Cacheable => true;
}

/// <summary>
/// Merges the realm-role snapshot with the user's Access grants. Grants are cached per user for 30 seconds in the
/// shared module cache when the host has one (Access evicts on change, the backplane reaches every replica), otherwise
/// in memory; a request reuses its first answer.
/// <para>
/// Access being slow or down never fails the caller's request: a load gets <see cref="LoadBudget"/>, after which the
/// user's last good grants (kept in process for <see cref="LastGoodLifetime"/>) or no grants are used. After a
/// transient failure the process stops asking Access for <see cref="FailureBackoff"/>, so a stalled Access costs one
/// request a short wait instead of every request the full HTTP resilience budget.
/// </para>
/// </summary>
public sealed class AccessSnapshotResolver(
    IAccessSnapshotSource source,
    IServiceProvider services,
    IMemoryCache memory,
    IHttpContextAccessor accessor,
    ILogger<AccessSnapshotResolver> logger) : IAccessSnapshotResolver
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    /// <summary>How long one snapshot load may take before the request carries on without it.</summary>
    public static readonly TimeSpan LoadBudget = TimeSpan.FromSeconds(3);
    /// <summary>How long a user's last good grants stand in while Access cannot answer.</summary>
    public static readonly TimeSpan LastGoodLifetime = TimeSpan.FromMinutes(5);
    /// <summary>How long the process skips Access after a timeout or an unreachable Access.</summary>
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(15);
    internal const string BackoffKey = "velotime:access:snapshot:backoff";
    private static readonly object ItemKey = new();

    public Task<AccessSnapshotDTO> GetAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
        GetAsync(user, reuseRequest: true, cancellationToken);

    public Task<AccessSnapshotDTO> RecheckAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
        GetAsync(user, reuseRequest: false, cancellationToken);

    private async Task<AccessSnapshotDTO> GetAsync(ClaimsPrincipal user, bool reuseRequest, CancellationToken cancellationToken)
    {
        var snapshot = AdministrationAuthorization.RealmSnapshot(user);
        // Break-glass admins still load their grants: coach grants they gave themselves (testing) live in Access only.
        if (AdministrationAuthorization.IsServiceAccount(user)) return snapshot;
        // sub, or NameIdentifier on hosts that map inbound claims (Timing, Statistics, Facilities).
        var subject = AdministrationAuthorization.UserId(user)?.ToString("N")
                      ?? user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(subject)) return snapshot;

        var items = accessor.HttpContext?.Items;
        if (reuseRequest && items?[ItemKey] is (string cachedSubject, AccessSnapshotDTO cached) && cachedSubject == subject)
            return Copy(snapshot.Merge(cached));

        var grants = await LoadCachedAsync(user, subject, cancellationToken);
        if (items is not null) items[ItemKey] = (subject, grants);
        return Copy(snapshot.Merge(grants));
    }

    private async Task<AccessSnapshotDTO> LoadCachedAsync(ClaimsPrincipal user, string subject, CancellationToken cancellationToken)
    {
        var key = Guid.TryParse(subject, out var id) ? AccessCacheKeys.Snapshot(id) : $"velotime:access:snapshot:v1:{subject}";
        var lastGoodKey = $"{key}:last-good";
        try
        {
            if (!source.Cacheable) return await LoadWithinBudgetAsync(user, cancellationToken);
            AccessSnapshotDTO grants;
            if (services.GetService<HybridCache>() is { } hybrid)
                grants = await hybrid.GetOrCreateAsync(key, (resolver: this, user),
                    static async (state, ct) => await state.resolver.LoadWithinBudgetAsync(state.user, ct),
                    new HybridCacheEntryOptions { Expiration = Lifetime, LocalCacheExpiration = Lifetime },
                    [AccessCacheKeys.SnapshotTag], cancellationToken);
            else
                grants = await memory.GetOrCreateAsync(key, async entry =>
                {
                    entry.AbsoluteExpirationRelativeToNow = Lifetime;
                    return await LoadWithinBudgetAsync(user, cancellationToken);
                }) ?? AccessSnapshotDTO.Empty(id);
            memory.Set(lastGoodKey, grants, LastGoodLifetime);
            return grants;
        }
        catch (AccessSnapshotUnavailableException exception)
        {
            if (source.Cacheable && memory.TryGetValue(lastGoodKey, out AccessSnapshotDTO? lastGood) && lastGood is not null)
            {
                logger.LogWarning(exception, "Access snapshot unavailable; using the user's last good grants for this request.");
                return lastGood;
            }
            // Fail closed: no grants until Access answers again. Nothing is cached, so a later check retries.
            logger.LogWarning(exception, "Access snapshot unavailable; denying grant-based permissions for this request.");
            return AccessSnapshotDTO.Empty(id);
        }
    }

    /// <summary>
    /// One load from the source, bounded by <see cref="LoadBudget"/>. Timeouts and transient failures start the
    /// process-wide <see cref="FailureBackoff"/>; during it loads fail at once.
    /// </summary>
    private async Task<AccessSnapshotDTO> LoadWithinBudgetAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (source.Cacheable && memory.TryGetValue(BackoffKey, out _))
            throw new AccessSnapshotUnavailableException("Access failed moments ago; not asking again yet.", transient: true);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(LoadBudget);
        try
        {
            return await source.LoadAsync(user, budget.Token);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            StartBackoff();
            throw new AccessSnapshotUnavailableException($"Access did not answer within {LoadBudget.TotalSeconds:0} s.", exception, transient: true);
        }
        catch (AccessSnapshotUnavailableException exception) when (exception.Transient)
        {
            StartBackoff();
            throw;
        }
    }

    private void StartBackoff()
    {
        if (source.Cacheable) memory.Set(BackoffKey, true, FailureBackoff);
    }

    private static AccessSnapshotDTO Copy(AccessSnapshotDTO snapshot) => new()
    {
        UserId = snapshot.UserId,
        PlatformAdministrator = snapshot.PlatformAdministrator,
        Permissions = snapshot.Permissions.Select(p => new AccessPermissionEntry(p.Permission, p.ObjectType, p.ObjectId)).ToList()
    };
}

public sealed class AccessSnapshotUnavailableException(string message, Exception? inner = null, bool transient = false) : Exception(message, inner)
{
    public AccessSnapshotUnavailableException(string message, bool transient) : this(message, null, transient) { }

    /// <summary>Access itself could not answer (timeout, unreachable, 5xx), as opposed to refusing this user.</summary>
    public bool Transient { get; } = transient;
}

/// <summary>Asks Access for the caller's grants with the caller's own bearer token (module APIs).</summary>
public sealed class HttpAccessSnapshotSource(IHttpClientFactory clients, IHttpContextAccessor accessor) : IAccessSnapshotSource
{
    public const string ClientName = "velotime-access-snapshot";

    public async Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var id = AdministrationAuthorization.UserId(user);
        if (id is null) return AccessSnapshotDTO.Empty(Guid.Empty);
        if (!AuthenticationHeaderValue.TryParse(accessor.HttpContext?.Request.Headers.Authorization.ToString(), out var authorization) ||
            !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return AccessSnapshotDTO.Empty(id.Value);
        return await AccessSnapshotHttp.LoadAsync(clients.CreateClient(ClientName), authorization, id.Value, cancellationToken);
    }
}

public static class AccessSnapshotHttp
{
    public static async Task<AccessSnapshotDTO> LoadAsync(HttpClient client, AuthenticationHeaderValue authorization, Guid userId,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AccessRoutes.MySnapshot);
        request.Headers.Authorization = authorization;
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new AccessSnapshotUnavailableException($"Access answered {(int)response.StatusCode}.",
                    transient: (int)response.StatusCode >= 500 || response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests);
            var snapshot = await response.Content.ReadFromJsonAsync<AccessSnapshotDTO>(cancellationToken)
                           ?? throw new AccessSnapshotUnavailableException("Access returned no snapshot.");
            if (snapshot.UserId != userId) throw new AccessSnapshotUnavailableException("Access returned another user's snapshot.");
            return snapshot;
        }
        catch (AccessSnapshotUnavailableException) { throw; }
        catch (JsonException exception) { throw new AccessSnapshotUnavailableException("Access returned an unreadable snapshot.", exception); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            // HttpRequestException, timeouts, and the resilience pipeline's own rejections (Polly's
            // TimeoutRejectedException and BrokenCircuitException derive from neither of the above).
            throw new AccessSnapshotUnavailableException("Access unreachable or timed out.", exception, transient: true);
        }
    }
}

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;

namespace VeloTime.Module.Common;

/// <summary>
/// Personal access tokens as a second bearer format (docs/live-rider-feed-plan.md "Third-party sign-in"). A bearer
/// starting <c>vt_pat_</c> goes to the <see cref="Scheme"/> handler, any other to the Keycloak JWT handler. A token is
/// accepted only on endpoints marked with <see cref="AllowPersonalToken{TBuilder}"/> for one of its scopes;
/// <see cref="UsePersonalTokenScopes"/> answers 403 everywhere else.
/// </summary>
public static class PersonalTokenAuthentication
{
    public const string Scheme = "PersonalToken";
    public const string SelectorScheme = "BearerOrPersonalToken";
    /// <summary>One claim per scope the token carries.</summary>
    public const string ScopeClaim = "scope";
    public const string TokenIdClaim = "velotime_token_id";
    /// <summary>The token's end as Unix seconds, when it has one.</summary>
    public const string ExpiresClaim = "velotime_token_exp";
    /// <summary>What a 503 tells the client to wait when the token could not be checked.</summary>
    public static readonly TimeSpan UnavailableRetryAfter = TimeSpan.FromSeconds(5);
    private static readonly object UnavailableKey = new();

    /// <summary>
    /// Adds the personal token scheme next to the JWT bearer and makes the selector the default scheme. Call after
    /// <c>AddModuleAuthentication</c>. <typeparamref name="TResolver"/> turns a presented token into its identity.
    /// </summary>
    public static IServiceCollection AddPersonalTokenAuthentication<TResolver>(this IServiceCollection services)
        where TResolver : class, IPersonalTokenResolver
    {
        services.TryAddScoped<IPersonalTokenResolver, TResolver>();
        services.AddAuthentication(options =>
            {
                options.DefaultScheme = SelectorScheme;
                options.DefaultAuthenticateScheme = SelectorScheme;
                options.DefaultChallengeScheme = SelectorScheme;
                options.DefaultForbidScheme = SelectorScheme;
            })
            .AddScheme<AuthenticationSchemeOptions, PersonalTokenAuthenticationHandler>(Scheme, null)
            .AddPolicyScheme(SelectorScheme, null, options => options.ForwardDefaultSelector = context =>
                PersonalTokenFormat.LooksLikeToken(BearerValue(context.Request)) ? Scheme : JwtBearerDefaults.AuthenticationScheme);
        return services;
    }

    /// <summary>Lets personal tokens carrying <paramref name="scope"/> call these endpoints (any token when null).</summary>
    public static TBuilder AllowPersonalToken<TBuilder>(this TBuilder builder, string? scope = PersonalTokenScopes.LiveRead)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new PersonalTokenScopeMetadata(scope));

    /// <summary>Answers 403 to a personal token on an endpoint that does not allow it. Call after <c>UseAuthentication</c>.</summary>
    public static IApplicationBuilder UsePersonalTokenScopes(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (IsPersonalToken(context.User))
        {
            var allowed = context.GetEndpoint()?.Metadata.GetOrderedMetadata<PersonalTokenScopeMetadata>() ?? [];
            if (!allowed.Any(m => m.Scope is null || context.User.HasClaim(ScopeClaim, m.Scope)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.Headers.WWWAuthenticate = "Bearer error=\"insufficient_scope\"";
                return;
            }
        }
        await next(context);
    });

    public static bool IsPersonalToken(ClaimsPrincipal user) => user.HasClaim(c => c.Type == TokenIdClaim);

    /// <summary>
    /// True when this request's personal token could not be checked (<see cref="PersonalTokenUnavailableException"/>), so
    /// it is neither accepted nor rejected. The <see cref="Scheme"/> challenge then answers 503 instead of 401; a host
    /// whose default challenge is another scheme must send these requests to it.
    /// </summary>
    public static bool CouldNotBeChecked(HttpContext context) => context.Items.ContainsKey(UnavailableKey);

    internal static void MarkUnavailable(HttpContext context) => context.Items[UnavailableKey] = true;

    /// <summary>The bearer value of the request, or null when it has none.</summary>
    public static string? BearerValue(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }

    public static ClaimsPrincipal Principal(PersonalTokenIdentityDTO identity)
    {
        var claims = new List<Claim>
        {
            new("sub", identity.UserId.ToString()),
            new(ClaimTypes.NameIdentifier, identity.UserId.ToString()),
            new(TokenIdClaim, identity.TokenId.ToString()),
        };
        claims.AddRange(identity.Scopes.Select(scope => new Claim(ScopeClaim, scope)));
        if (identity.ExpiresAt is { } expires)
            claims.Add(new Claim(ExpiresClaim, expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme, "sub", null));
    }

    /// <summary>The identity a <see cref="Principal"/> was built from, or null for other principals.</summary>
    public static PersonalTokenIdentityDTO? Identity(ClaimsPrincipal user)
    {
        if (!Guid.TryParse(user.FindFirstValue(TokenIdClaim), out var tokenId) || AdministrationAuthorization.UserId(user) is not { } userId)
            return null;
        DateTimeOffset? expires = long.TryParse(user.FindFirstValue(ExpiresClaim), CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        return new PersonalTokenIdentityDTO(tokenId, userId, user.FindAll(ScopeClaim).Select(c => c.Value).ToList(), expires);
    }
}

public sealed record PersonalTokenScopeMetadata(string? Scope);

/// <summary>Resolves a presented personal token to what it stands for; null when it is not (or no longer) valid.</summary>
public interface IPersonalTokenResolver
{
    Task<PersonalTokenIdentityDTO?> ResolveAsync(string token, CancellationToken cancellationToken);
}

public sealed class PersonalTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IPersonalTokenResolver resolver) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var value = PersonalTokenAuthentication.BearerValue(Request);
        if (!PersonalTokenFormat.LooksLikeToken(value)) return AuthenticateResult.NoResult();
        PersonalTokenIdentityDTO? identity;
        try
        {
            identity = await resolver.ResolveAsync(value, Context.RequestAborted);
        }
        catch (PersonalTokenUnavailableException exception)
        {
            Logger.LogWarning(exception, "Personal token could not be checked.");
            PersonalTokenAuthentication.MarkUnavailable(Context);
            return AuthenticateResult.Fail("The token could not be checked.");
        }
        if (identity is null) return AuthenticateResult.Fail("Invalid token.");
        return AuthenticateResult.Success(new AuthenticationTicket(PersonalTokenAuthentication.Principal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (PersonalTokenAuthentication.CouldNotBeChecked(Context))
        {
            // The token may be fine: a 401 would make clients discard it or ask for a new sign-in.
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            Response.Headers.RetryAfter = ((int)PersonalTokenAuthentication.UnavailableRetryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            return Task.CompletedTask;
        }
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        return Task.CompletedTask;
    }
}

public sealed class PersonalTokenUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Module APIs: asks Access what a token stands for (<see cref="AccessRoutes.MyPersonalToken"/>, with the token as
/// bearer) and caches the answer for 30 seconds under the token id, with a hash of the secret so only the same token
/// matches. Access evicts the entry when the token is revoked.
/// </summary>
public sealed class HttpPersonalTokenResolver(IHttpClientFactory clients, IServiceProvider services, TimeProvider? time = null)
    : IPersonalTokenResolver
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    public async Task<PersonalTokenIdentityDTO?> ResolveAsync(string token, CancellationToken cancellationToken)
    {
        if (!PersonalTokenFormat.TryParse(token, out var id, out var secret)) return null;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
        var key = AccessCacheKeys.PersonalToken(id);
        var hybrid = services.GetService<HybridCache>();
        CachedPersonalToken? cached = null;
        if (hybrid is not null)
            cached = await hybrid.GetOrCreateAsync<CachedPersonalToken?>(key, static _ => ValueTask.FromResult<CachedPersonalToken?>(null),
                new HybridCacheEntryOptions { Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite },
                cancellationToken: cancellationToken);
        if (cached is null || !FixedTimeEquals(cached.SecretHash, hash))
        {
            var identity = await LoadAsync(token, id, cancellationToken);
            if (identity is null) return null;
            cached = new CachedPersonalToken
            {
                SecretHash = hash, TokenId = identity.TokenId, UserId = identity.UserId,
                Scopes = string.Join(' ', identity.Scopes), ExpiresAt = identity.ExpiresAt
            };
            if (hybrid is not null)
                await hybrid.SetAsync(key, cached, new HybridCacheEntryOptions { Expiration = Lifetime, LocalCacheExpiration = Lifetime },
                    [AccessCacheKeys.SnapshotTag], cancellationToken);
        }
        if (cached.ExpiresAt is { } end && end <= (time ?? TimeProvider.System).GetUtcNow()) return null;
        return new PersonalTokenIdentityDTO(cached.TokenId, cached.UserId, cached.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            cached.ExpiresAt);
    }

    private static bool FixedTimeEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(left), Encoding.ASCII.GetBytes(right));

    private async Task<PersonalTokenIdentityDTO?> LoadAsync(string token, Guid id, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AccessRoutes.MyPersonalToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await clients.CreateClient(HttpAccessSnapshotSource.ClientName).SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return null;
            if (!response.IsSuccessStatusCode) throw new PersonalTokenUnavailableException($"Access answered {(int)response.StatusCode}.");
            var identity = await response.Content.ReadFromJsonAsync<PersonalTokenIdentityDTO>(cancellationToken)
                           ?? throw new PersonalTokenUnavailableException("Access returned no token.");
            return identity.TokenId == id ? identity : throw new PersonalTokenUnavailableException("Access returned another token.");
        }
        catch (HttpRequestException exception) { throw new PersonalTokenUnavailableException("Access unreachable.", exception); }
        catch (JsonException exception) { throw new PersonalTokenUnavailableException("Access returned an unreadable token.", exception); }
        catch (PersonalTokenUnavailableException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            // Timeouts and the resilience pipeline's own rejections (TimeoutRejectedException, BrokenCircuitException).
            throw new PersonalTokenUnavailableException("Access timed out or refused the call.", exception);
        }
    }

    /// <summary>A flat class for the module cache serializer (no nested objects in positional records).</summary>
    public sealed class CachedPersonalToken
    {
        public string SecretHash { get; set; } = "";
        public Guid TokenId { get; set; }
        public Guid UserId { get; set; }
        public string Scopes { get; set; } = "";
        public DateTimeOffset? ExpiresAt { get; set; }
    }
}

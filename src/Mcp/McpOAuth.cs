using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.Module.Common.Keycloak;

namespace VeloTime.Mcp;

/// <summary>
/// Sign-in through Keycloak (docs/mcp-server-plan.md "Signing in", phase 2). The server is an OAuth resource server:
/// it publishes Protected Resource Metadata naming the Keycloak realm, accepts Keycloak access tokens whose audience
/// is <see cref="Resource"/> and that carry the <see cref="Scope"/> scope, and swaps them for a token the domain APIs
/// accept with Keycloak's standard token exchange (RFC 8693), authenticating as <see cref="ClientId"/>. Off until
/// <c>Mcp:OAuth:Resource</c> is set; personal access tokens with mcp:read keep working either way.
/// </summary>
public sealed class McpOAuthOptions
{
    public const string Section = "Mcp:OAuth";
    public const string Scheme = "Keycloak";

    /// <summary>The MCP server's own URL as clients enter it, for example https://mcp.development.veloti.me/.</summary>
    public string? Resource { get; set; }

    /// <summary>The Keycloak client scope that puts <see cref="Resource"/> in the token's audience.</summary>
    public string Scope { get; set; } = "velotime-mcp";

    /// <summary>The confidential Keycloak client that exchanges tokens (standard token exchange enabled).</summary>
    public string ClientId { get; set; } = McpDelegatedTokens.ExchangeClientId;

    /// <summary>Its secret, when the pod's service account token (KeycloakIdentity:TokenPath) is not used.</summary>
    public string? ClientSecret { get; set; }

    public bool Enabled => !string.IsNullOrWhiteSpace(Resource);

    /// <summary>True when the user signed in with a Keycloak token that carries the MCP scope.</summary>
    public bool HasScope(ClaimsPrincipal user) =>
        user.FindAll("scope").SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(Scope, StringComparer.Ordinal);
}

/// <summary>Who may call the tools: a personal token with mcp:read, or a Keycloak token for this server.</summary>
public static class McpCaller
{
    public static bool Allowed(ClaimsPrincipal user, McpOAuthOptions oauth)
    {
        if (user.Identity?.IsAuthenticated != true) return false;
        if (PersonalTokenAuthentication.IsPersonalToken(user))
            return user.HasClaim(PersonalTokenAuthentication.ScopeClaim, PersonalTokenScopes.McpRead);
        return oauth.Enabled && oauth.HasScope(user);
    }
}

public sealed class ApiTokenUnavailableException(string message, Exception? inner = null, bool signInAgain = false)
    : Exception(message, inner)
{
    /// <summary>Keycloak answered invalid_grant: the rider's session ended or was revoked, so only a new sign-in helps.</summary>
    public bool SignInAgain { get; } = signInAgain;
}

/// <summary>
/// Swaps a caller's Keycloak token for one the domain APIs accept (audience https://veloti.me, same subject, so Access
/// grants and privacy apply unchanged), and keeps it in memory until shortly before it ends. The spec forbids passing
/// the caller's token on to another resource, so this server never forwards it.
/// </summary>
public sealed class ApiTokenExchange(IHttpClientFactory clients, IMemoryCache cache, Microsoft.Extensions.Options.IOptions<McpOAuthOptions> options,
    IConfiguration configuration, TimeProvider time)
{
    public const string ClientName = "keycloak-token-exchange";
    private const string TokenExchange = "urn:ietf:params:oauth:grant-type:token-exchange";
    private const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";
    private const string JwtBearerAssertion = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);
    private static readonly ConcurrentDictionary<string, Task<string>> InFlight = new();

    public async Task<string> ExchangeAsync(string subjectToken, CancellationToken cancellationToken)
    {
        var key = "mcp-api-token:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subjectToken)));
        if (cache.TryGetValue(key, out string? cached) && cached is not null) return cached;
        // One exchange per token at a time: concurrent tool calls share it, later ones find the cached token. The
        // shared request is not cancelled with any one caller (the HttpClient timeout bounds it).
        var flight = InFlight.GetOrAdd(key, _ => ExchangeAndCacheAsync(key, subjectToken));
        try
        {
            return await flight.WaitAsync(cancellationToken);
        }
        finally
        {
            // Also when the exchange finished before GetOrAdd stored it.
            if (flight.IsCompleted) InFlight.TryRemove(new KeyValuePair<string, Task<string>>(key, flight));
        }
    }

    private async Task<string> ExchangeAndCacheAsync(string key, string subjectToken)
    {
        try
        {
            var (token, expiresIn) = await RequestAsync(subjectToken, CancellationToken.None);
            var lifetime = TimeSpan.FromSeconds(expiresIn) - Margin;
            if (lifetime > TimeSpan.Zero)
                cache.Set(key, token, new MemoryCacheEntryOptions { AbsoluteExpiration = time.GetUtcNow() + lifetime, Size = 1 });
            return token;
        }
        finally
        {
            // Done either way: the next caller finds the cached token or starts a new exchange, never an old failure.
            InFlight.TryRemove(key, out _);
        }
    }

    private async Task<(string Token, int ExpiresIn)> RequestAsync(string subjectToken, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = TokenExchange,
            ["subject_token"] = subjectToken,
            ["subject_token_type"] = AccessTokenType,
            ["requested_token_type"] = AccessTokenType,
            ["client_id"] = settings.ClientId,
        };
        if (ServiceAccountClientAssertion.ConfiguredTokenPath(configuration) is { } path)
        {
            // The pod's service account token (federated-jwt), read for every request: the kubelet rewrites it.
            form["client_assertion_type"] = JwtBearerAssertion;
            form["client_assertion"] = (await File.ReadAllTextAsync(path, cancellationToken)).Trim();
        }
        else if (!string.IsNullOrEmpty(settings.ClientSecret))
            form["client_secret"] = settings.ClientSecret;

        try
        {
            using var response = await clients.CreateClient(ClientName)
                .PostAsync("protocol/openid-connect/token", new FormUrlEncodedContent(form), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var ended = response.StatusCode == System.Net.HttpStatusCode.BadRequest
                            && (await response.Content.ReadAsStringAsync(cancellationToken)).Contains("\"invalid_grant\"", StringComparison.Ordinal);
                throw new ApiTokenUnavailableException($"Keycloak refused the token exchange ({(int)response.StatusCode}).", signInAgain: ended);
            }
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);
            var token = body.RootElement.GetProperty("access_token").GetString()
                        ?? throw new ApiTokenUnavailableException("Keycloak returned no token.");
            var expiresIn = body.RootElement.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? seconds : 60;
            return (token, expiresIn);
        }
        catch (ApiTokenUnavailableException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
                                              or TaskCanceledException)
        {
            throw new ApiTokenUnavailableException("The token exchange failed.", exception);
        }
    }
}

/// <summary>The bearer the rider reads send: the caller's personal token as is, or the exchanged Keycloak token.</summary>
public sealed class CallerApiToken(IHttpContextAccessor accessor, ApiTokenExchange exchange)
{
    public async Task<string?> GetAsync(CancellationToken cancellationToken)
    {
        if (accessor.HttpContext is not { } context || PersonalTokenAuthentication.BearerValue(context.Request) is not { } value)
            return null;
        if (PersonalTokenFormat.LooksLikeToken(value)) return value;
        if (context.User.Identity?.IsAuthenticated == true && !PersonalTokenAuthentication.IsPersonalToken(context.User))
            return await exchange.ExchangeAsync(value, cancellationToken);
        return null;
    }
}

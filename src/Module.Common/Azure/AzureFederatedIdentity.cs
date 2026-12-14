using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;

namespace VeloTime.Module.Common.Azure;

/// <summary>
/// Settings under <c>AzureIdentity</c> for reaching Azure resources without a stored secret
/// (docs/azure-workload-identity-plan.md). UKS publishes no service account issuer Azure can read, so Keycloak brokers:
/// the pod's projected Kubernetes service account token (audience: the realm issuer) authenticates the pod's Keycloak
/// client, and the Keycloak access token that comes back (audience <c>api://AzureADTokenExchange</c>) is the client
/// assertion for the user-assigned managed identity's federated credential.
/// </summary>
/// <remarks>
/// <c>AzureIdentity:KeycloakScope</c> names an optional Keycloak client scope to request. Keycloak finds a federated
/// client by its ServiceAccount, so a pod that also calls VeloTime APIs authenticates one client for both: the Azure
/// audience and subject come from that scope, the API audience and roles from the <c>velotime</c> scope.
/// </remarks>
public sealed record AzureIdentitySettings(string TenantId, string ClientId, string KeycloakClientId, Uri KeycloakTokenEndpoint, string TokenPath, string? KeycloakScope = null)
{
    public const string Section = "AzureIdentity";
    public const string DefaultTokenPath = "/var/run/secrets/velotime/identity/token";

    /// <summary>
    /// The settings, or null when <c>AzureIdentity:ClientId</c>, <c>AzureIdentity:TenantId</c> or
    /// <c>AzureIdentity:KeycloakClientId</c> is missing (secret-based connections stay in use). The Keycloak realm comes
    /// from <c>ConnectionStrings:keycloak</c>, the same realm issuer the projected token names as its audience.
    /// </summary>
    public static AzureIdentitySettings? From(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        var tenantId = section["TenantId"];
        var clientId = section["ClientId"];
        var keycloakClientId = section["KeycloakClientId"];
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(keycloakClientId))
        {
            return null;
        }

        var realm = configuration.GetConnectionString("keycloak");
        if (string.IsNullOrWhiteSpace(realm) || !Uri.TryCreate(realm.TrimEnd('/') + "/protocol/openid-connect/token", UriKind.Absolute, out var endpoint))
        {
            throw new InvalidOperationException($"{Section} needs ConnectionStrings:keycloak (the Keycloak realm URL) to exchange the service account token.");
        }

        var tokenPath = section["TokenPath"];
        var scope = section["KeycloakScope"];
        return new AzureIdentitySettings(tenantId.Trim(), clientId.Trim(), keycloakClientId.Trim(), endpoint,
            string.IsNullOrWhiteSpace(tokenPath) ? DefaultTokenPath : tokenPath,
            string.IsNullOrWhiteSpace(scope) ? null : scope.Trim());
    }
}

/// <summary>Creates the Azure credential for <see cref="AzureIdentitySettings"/>.</summary>
public static class AzureFederatedIdentity
{
    private const string JwtBearerAssertion = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    // The assertion is fetched only when Azure.Identity refreshes its Entra token (about hourly), so one client is plenty.
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>The credential, or null when <c>AzureIdentity</c> is not configured.</summary>
    public static TokenCredential? CreateCredential(IConfiguration configuration) =>
        AzureIdentitySettings.From(configuration) is { } settings ? CreateCredential(settings) : null;

    public static TokenCredential CreateCredential(AzureIdentitySettings settings, HttpClient? http = null) =>
        new ClientAssertionCredential(settings.TenantId, settings.ClientId,
            cancellationToken => ExchangeAsync(settings, http ?? SharedHttp, cancellationToken));

    /// <summary>Swaps the projected service account token for a Keycloak access token to use as the Entra client assertion.</summary>
    public static async Task<string> ExchangeAsync(AzureIdentitySettings settings, HttpClient http, CancellationToken cancellationToken)
    {
        // The kubelet rewrites the projected token before it expires, so read it on every exchange.
        var serviceAccountToken = (await File.ReadAllTextAsync(settings.TokenPath, cancellationToken)).Trim();
        var fields = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = settings.KeycloakClientId,
            ["client_assertion_type"] = JwtBearerAssertion,
            ["client_assertion"] = serviceAccountToken,
        };
        if (settings.KeycloakScope is { } scope)
        {
            fields["scope"] = scope;
        }

        using var form = new FormUrlEncodedContent(fields);
        using var response = await http.PostAsync(settings.KeycloakTokenEndpoint, form, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // Keycloak answers invalid_client for every assertion problem; its CLIENT_LOGIN_ERROR event says which.
            throw new CredentialUnavailableException(
                $"Keycloak refused the service account token for client '{settings.KeycloakClientId}' (HTTP {(int)response.StatusCode}).");
        }

        var token = await response.Content.ReadFromJsonAsync<KeycloakTokenResponse>(cancellationToken);
        return !string.IsNullOrEmpty(token?.AccessToken)
            ? token.AccessToken
            : throw new CredentialUnavailableException($"Keycloak returned no access token for client '{settings.KeycloakClientId}'.");
    }

    private sealed record KeycloakTokenResponse([property: JsonPropertyName("access_token")] string? AccessToken);
}

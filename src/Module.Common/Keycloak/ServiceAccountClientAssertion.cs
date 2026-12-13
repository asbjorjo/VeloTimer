using Duende.AccessTokenManagement;
using Duende.IdentityModel.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace VeloTime.Module.Common.Keycloak;

/// <summary>
/// Authenticates the host's Keycloak service clients with the pod's projected Kubernetes service account token instead
/// of a client secret (docs/azure-workload-identity-plan.md, "Keycloak service clients"). The Keycloak client uses the
/// <c>federated-jwt</c> authenticator bound to Keycloak's Kubernetes identity provider and the pod's ServiceAccount; the
/// token's audience is the realm issuer. Configured by <c>KeycloakIdentity:TokenPath</c>; without it the clients keep
/// their secrets.
/// </summary>
public sealed class ServiceAccountClientAssertion(string tokenPath) : IClientAssertionService
{
    public const string TokenPathKey = "KeycloakIdentity:TokenPath";
    private const string JwtBearerAssertion = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    public string TokenPath { get; } = tokenPath;

    /// <summary>The configured token path, or null when service clients use secrets.</summary>
    public static string? ConfiguredTokenPath(IConfiguration configuration) =>
        configuration[TokenPathKey] is { } path && !string.IsNullOrWhiteSpace(path) ? path.Trim() : null;

    public async Task<ClientAssertion?> GetClientAssertionAsync(ClientCredentialsClientName? clientName = null,
        TokenRequestParameters? parameters = null, CancellationToken ct = default)
    {
        // The kubelet rewrites the projected token before it expires, so read it for every token request.
        var token = (await File.ReadAllTextAsync(TokenPath, ct)).Trim();
        return new ClientAssertion { Type = JwtBearerAssertion, Value = token };
    }
}

public static class ServiceAccountClientAssertionExtensions
{
    /// <summary>
    /// Sends the service account token as the client assertion for every client credentials client in this host when
    /// <c>KeycloakIdentity:TokenPath</c> is set. Returns whether it is in use (then no client secret is needed).
    /// </summary>
    public static bool AddServiceAccountClientAssertion(this IServiceCollection services, IConfiguration configuration)
    {
        if (ServiceAccountClientAssertion.ConfiguredTokenPath(configuration) is not { } path) return false;
        services.Replace(ServiceDescriptor.Singleton<IClientAssertionService>(new ServiceAccountClientAssertion(path)));
        return true;
    }
}

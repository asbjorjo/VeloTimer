using VeloTime.WebUI.Keycloak;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using System.Net;

namespace VeloTime.WebUI.Mud.Services;

public class ProfileService(IKeycloakClient keycloak, WebUiCache cache, IConfiguration? configuration = null) : IProfileService
{
    private const string realm = "velotime";

    public async Task<string> GetUsernameAsync(CancellationToken ct)
    {
        return await cache.GetPersonalAsync(
            "current-username", "string-v1",
            async (IKeycloakClient factoryClient, CancellationToken token) =>
            {
                var account = await factoryClient.GetAccountAsync(false, realm, token);
                if (account is null || string.IsNullOrWhiteSpace(account.Username))
                    throw new HttpRequestException("The current username could not be resolved.", null, HttpStatusCode.BadGateway);
                return account.Username;
            },
            tags: null,
            cancellationToken: ct);
    }

    public async Task<IEnumerable<LinkedAccountView>> GetLinkedAccountsAsync(CancellationToken ct)
    {
        var accounts = await keycloak.GetLinkedAccountsAsync(realm, ct);

        return accounts.Select(a => new LinkedAccountView {
            IsConnected = a.Connected,
            IsSocial = a.Social,
            DisplayName = a.DisplayName,
            ProviderName = a.ProviderName
        });
    }

    public async Task<string> GetLinkAccountAsync(string RedirectUri, string Provider, CancellationToken cancellation = default)
    {
        var link = await keycloak.BuildLinkingUriAsync(RedirectUri, realm, Provider, cancellation);

        return link.AccountLinkUri;
    }

    public async Task DeleteLinkedAccountAsync(string Provider, CancellationToken cancellationToken = default)
    {
        await AdministrationClientCall.ExecuteNoContent(() => keycloak.DeleteLinkedProviderAsync(realm, Provider, cancellationToken));
    }

    /// <summary>
    /// The Keycloak account API's view of the MCP client: the rider's consent (approval) and whether an assistant holds a
    /// session or an offline token. Read live, not cached, so a disconnect shows at once.
    /// </summary>
    public async Task<AssistantConnectionView> GetAssistantConnectionAsync(CancellationToken cancellationToken = default)
    {
        var applications = await keycloak.GetApplicationsAsync(null!, realm, cancellationToken);
        var mcp = applications?.FirstOrDefault(application => application.ClientId == AssistantConnectionView.McpClientId);
        return new AssistantConnectionView
        {
            ServerUrl = configuration?["Mcp:Url"] is { Length: > 0 } url ? url : null,
            Connected = mcp?.Consent is not null || mcp?.OfflineAccess == true,
            ConnectedSince = Time(mcp?.Consent?.CreatedDate),
            UpdatedAt = Time(mcp?.Consent?.LastUpdatedDate),
            OfflineAccess = mcp?.OfflineAccess == true,
            InUse = mcp?.InUse == true,
        };
    }

    /// <summary>
    /// Keycloak's "remove access": deletes the consent and revokes the client's offline tokens, so every assistant must
    /// ask again. Nothing to remove is not an error.
    /// </summary>
    public async Task DisconnectAssistantsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await AdministrationClientCall.ExecuteNoContent(() =>
                keycloak.DeleteConsentAsync(realm, AssistantConnectionView.McpClientId, cancellationToken));
        }
        catch (ApiException exception) when (exception.StatusCode == (int)HttpStatusCode.NotFound)
        {
        }
    }

    /// <summary>Keycloak's milliseconds since the epoch.</summary>
    private static DateTimeOffset? Time(double? milliseconds) =>
        milliseconds is > 0 and { } value ? DateTimeOffset.FromUnixTimeMilliseconds((long)value) : null;
}

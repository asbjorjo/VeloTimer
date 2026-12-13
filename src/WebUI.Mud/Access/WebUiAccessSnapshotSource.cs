using System.Net.Http.Headers;
using System.Security.Claims;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;

namespace VeloTime.WebUI.Mud.Access;

/// <summary>
/// The WebUI holds the user's access token server side, not in a request header, so it asks Access for the snapshot
/// with the stored token of the principal being checked (cookie requests and interactive circuits alike).
/// </summary>
public sealed class WebUiAccessSnapshotSource(IUserTokenManager tokens, IHttpClientFactory clients) : IAccessSnapshotSource
{
    public async Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var id = AdministrationAuthorization.UserId(user);
        if (id is null) return AccessSnapshotDTO.Empty(Guid.Empty);
        TokenResult<UserToken> token;
        try
        {
            // A token refresh calls Keycloak, which can time out like any upstream.
            token = await tokens.GetAccessTokenAsync(user, ct: cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AccessSnapshotUnavailableException("The signed-in user's access token could not be loaded.", exception, transient: true);
        }
        if (!token.Succeeded || string.IsNullOrEmpty(token.Token.AccessToken.ToString()))
            throw new AccessSnapshotUnavailableException("No access token for the signed-in user.");
        return await AccessSnapshotHttp.LoadAsync(clients.CreateClient(HttpAccessSnapshotSource.ClientName),
            new AuthenticationHeaderValue("Bearer", token.Token.AccessToken.ToString()), id.Value, cancellationToken);
    }
}

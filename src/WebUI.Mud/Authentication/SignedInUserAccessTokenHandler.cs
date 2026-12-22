using System.Security.Claims;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.DPoP;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.Extensions.Logging;

namespace VeloTime.WebUI.Mud;

/// <summary>
/// Adds the signed-in user's access token to backend calls, and sends anonymous visitors' calls without one.
/// </summary>
/// <remarks>
/// Duende's <c>AddUserAccessTokenHandler</c> asks for a user token on every request. For an anonymous visitor that
/// fails by design ("Cannot retrieve token: No active user", logged at Error by the token manager and at Warning by
/// the request handler), so every public page filled the logs with errors. This handler checks the user first and
/// only runs Duende's handler for signed-in users, so a token failure for a real user is still logged.
/// </remarks>
public sealed class SignedInUserAccessTokenHandler : DelegatingHandler
{
    private readonly IUserAccessor _users;
    private readonly HttpMessageInvoker _withToken;

    public SignedInUserAccessTokenHandler(
        IUserAccessor users,
        IUserTokenManager tokens,
        IDPoPNonceStore nonceStore,
        IDPoPProofService proofService,
        ILogger<AccessTokenRequestHandler> logger)
    {
        _users = users;
        var tokenHandler = new AccessTokenRequestHandler(nonceStore, proofService, new UserTokenRetriever(users, tokens), logger)
        {
            InnerHandler = new ForwardingHandler(SendWithoutTokenAsync),
        };
        _withToken = new HttpMessageInvoker(tokenHandler, disposeHandler: true);
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Use SendAsync.");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var user = await _users.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        return user.Identity is { IsAuthenticated: true }
            ? await _withToken.SendAsync(request, cancellationToken).ConfigureAwait(false)
            : await SendWithoutTokenAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private Task<HttpResponseMessage> SendWithoutTokenAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        base.SendAsync(request, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _withToken.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Same lookup as Duende's internal user token retriever, without request parameters or customizers.</summary>
    private sealed class UserTokenRetriever(IUserAccessor users, IUserTokenManager tokens) : AccessTokenRequestHandler.ITokenRetriever
    {
        public async Task<TokenResult<AccessTokenRequestHandler.IToken>> GetTokenAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var user = await users.GetCurrentUserAsync(ct).ConfigureAwait(false);
            var parameters = new UserTokenRequestParameters { ForceTokenRenewal = request.GetForceRenewal() };
            var result = await GetAccessTokenAsync(user, parameters, ct).ConfigureAwait(false);
            if (result.WasSuccessful(out var token, out var failure)) return token;
            return failure;
        }

        /// <summary>
        /// Duende reports a sign-in configuration it could not load as <see cref="InvalidOperationException"/>, also
        /// when the load was only cancelled because the visitor left the page. Pages expect cancellation or
        /// <see cref="HttpRequestException"/> from a backend call; anything else ends the visitor's circuit.
        /// Concurrent calls share one refresh, so a call can also fail because another one was cancelled: that is an
        /// <see cref="HttpRequestException"/> here, which the resilience handler retries.
        /// </summary>
        private async Task<TokenResult<UserToken>> GetAccessTokenAsync(ClaimsPrincipal user, UserTokenRequestParameters parameters, CancellationToken ct)
        {
            try
            {
                return await tokens.GetAccessTokenAsync(user, parameters, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw new OperationCanceledException(exception.Message, exception, ct);
                throw new HttpRequestException("The access token could not be refreshed.", exception);
            }
        }
    }

    private sealed class ForwardingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}

public static class SignedInUserAccessTokenHandlerExtensions
{
    /// <summary>
    /// Sends the signed-in user's access token, and anonymous visitors' calls without one, without logging a token
    /// failure for every anonymous call. Use instead of Duende's <c>AddUserAccessTokenHandler</c>.
    /// </summary>
    public static IHttpClientBuilder AddSignedInUserAccessTokenHandler(this IHttpClientBuilder builder) =>
        builder.AddHttpMessageHandler(provider => new SignedInUserAccessTokenHandler(
            provider.GetRequiredService<IUserAccessor>(),
            provider.GetRequiredService<IUserTokenManager>(),
            provider.GetRequiredService<IDPoPNonceStore>(),
            provider.GetRequiredService<IDPoPProofService>(),
            provider.GetRequiredService<ILogger<AccessTokenRequestHandler>>()));
}

using System.Net;
using System.Security.Claims;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.DPoP;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.Extensions.Logging;
using VeloTime.WebUI.Mud;

namespace VeloTime.Platform.Test;

public sealed class SignedInUserAccessTokenHandlerTests
{
    [Fact]
    public async Task AnonymousVisitorIsSentWithoutTokenAndWithoutAskingForOne()
    {
        var harness = new Harness(new ClaimsPrincipal(new ClaimsIdentity()));

        var response = await harness.Client.GetAsync("https://api.invalid/public");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Assert.Single(harness.Authorization));
        Assert.Equal(0, harness.Tokens.Calls);
        Assert.Empty(harness.Logs.Entries);
    }

    [Fact]
    public async Task SignedInUserIsSentWithTheirAccessToken()
    {
        var harness = new Harness(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "rider")], "cookie")));

        await harness.Client.GetAsync("https://api.invalid/me");

        Assert.Equal("Bearer user-token", Assert.Single(harness.Authorization));
        Assert.Equal(1, harness.Tokens.Calls);
    }

    [Fact]
    public async Task SignedInUserTokenFailureIsStillLogged()
    {
        var harness = new Harness(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "rider")], "cookie")), fail: true);

        await harness.Client.GetAsync("https://api.invalid/me");

        Assert.Null(Assert.Single(harness.Authorization));
        Assert.Contains(harness.Logs.Entries, level => level == LogLevel.Warning);
    }

    private sealed class Harness
    {
        public List<string?> Authorization { get; } = [];
        public FakeTokens Tokens { get; }
        public RecordingLogger Logs { get; } = new();
        public HttpClient Client { get; }

        public Harness(ClaimsPrincipal user, bool fail = false)
        {
            Tokens = new FakeTokens(fail);
            var handler = new SignedInUserAccessTokenHandler(new FixedUser(user), Tokens, new NoNonces(), new NoProofs(), Logs)
            {
                InnerHandler = new Terminal(request =>
                {
                    Authorization.Add(request.Headers.Authorization?.ToString());
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }),
            };
            Client = new HttpClient(handler);
        }
    }

    private sealed class FixedUser(ClaimsPrincipal user) : IUserAccessor
    {
        public Task<ClaimsPrincipal> GetCurrentUserAsync(CancellationToken ct = default) => Task.FromResult(user);
    }

    private sealed class FakeTokens(bool fail) : IUserTokenManager
    {
        public int Calls { get; private set; }

        public Task<TokenResult<UserToken>> GetAccessTokenAsync(ClaimsPrincipal user, UserTokenRequestParameters? parameters = null, CancellationToken ct = default)
        {
            Calls++;
            if (fail) return Task.FromResult<TokenResult<UserToken>>(TokenResult.Failure("refresh failed"));
            return Task.FromResult<TokenResult<UserToken>>(new UserToken
            {
                AccessToken = AccessToken.Parse("user-token"),
                AccessTokenType = AccessTokenType.Parse("Bearer"),
                ClientId = ClientId.Parse("webui"),
                Expiration = DateTimeOffset.UtcNow.AddMinutes(5),
            });
        }

        public Task RevokeRefreshTokenAsync(ClaimsPrincipal user, UserTokenRequestParameters? parameters = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class NoNonces : IDPoPNonceStore
    {
        public Task<DPoPNonce?> GetNonceAsync(DPoPNonceContext context, CancellationToken ct = default) => Task.FromResult<DPoPNonce?>(null);
        public Task StoreNonceAsync(DPoPNonceContext context, DPoPNonce nonce, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoProofs : IDPoPProofService
    {
        public Task<DPoPProof?> CreateProofTokenAsync(DPoPProofRequest request, CancellationToken ct = default) => Task.FromResult<DPoPProof?>(null);
        public DPoPProofThumbprint? GetProofKeyThumbprint(DPoPProofKey dpopProofKey) => null;
    }

    private sealed class RecordingLogger : ILogger<AccessTokenRequestHandler>
    {
        public List<LogLevel> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(logLevel);
    }

    private sealed class Terminal(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}

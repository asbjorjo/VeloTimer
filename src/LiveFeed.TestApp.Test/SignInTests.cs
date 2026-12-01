using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using VeloTime.LiveFeed.TestApp;

namespace VeloTime.LiveFeed.TestApp.Test;

public sealed class SignInTests
{
    [Fact]
    public async Task PkceCallbackRejectsWrongStateAndExchangesCodeWithVerifier()
    {
        var authorizationUrl = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? verifier = null;
        using var fake = new HttpClient(new Handler(async request =>
        {
            if (request.Method == HttpMethod.Get)
                return Json("""{"issuer":"https://auth.development.veloti.me/realms/velotime","authorization_endpoint":"https://auth.development.veloti.me/realms/velotime/protocol/openid-connect/auth","token_endpoint":"https://auth.development.veloti.me/realms/velotime/protocol/openid-connect/token"}""");
            var form = QueryHelpers.ParseQuery("?" + await request.Content!.ReadAsStringAsync());
            Assert.Equal("authorization_code", form["grant_type"].ToString());
            Assert.Equal("test-code", form["code"].ToString());
            verifier = form["code_verifier"].ToString();
            return Json("""{"access_token":"access-secret","refresh_token":"refresh-secret","expires_in":300,"token_type":"Bearer"}""");
        }));
        using var output = new StringWriter();
        var auth = new SignIn(fake, output, url => authorizationUrl.SetResult(url));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var login = auth.LoginAsync(cancel.Token);
        var url = new Uri(await authorizationUrl.Task.WaitAsync(cancel.Token));
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        var redirect = query["redirect_uri"].ToString();
        using var browser = new HttpClient();
        using var wrong = await browser.GetAsync($"{redirect}?code=test-code&state=wrong", cancel.Token);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.False(login.IsCompleted);
        using var correct = await browser.GetAsync($"{redirect}?code=test-code&state={Uri.EscapeDataString(query["state"].ToString())}", cancel.Token);
        Assert.Equal(HttpStatusCode.OK, correct.StatusCode);
        var tokens = await login;
        Assert.Equal("access-secret", tokens.AccessToken);
        Assert.Equal("refresh-secret", tokens.RefreshToken);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier!)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(query["code_challenge"].ToString(), challenge);
        Assert.DoesNotContain("access-secret", output.ToString());
        Assert.DoesNotContain("refresh-secret", output.ToString());
        Assert.DoesNotContain(verifier!, output.ToString());
    }

    [Fact]
    public async Task MissingRefreshTokenIsAnError()
    {
        using var http = new HttpClient(new Handler(_ => Task.FromException<HttpResponseMessage>(
            new InvalidOperationException("Unexpected HTTP request"))));
        var auth = new SignIn(http, TextWriter.Null, _ => { });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            auth.RefreshAsync(new Tokens("access", null, DateTimeOffset.UtcNow), CancellationToken.None));
        Assert.Contains("No refresh token", error.Message);
    }

    [Fact]
    public async Task RefreshExchangesTheRefreshTokenAndRetainsItWhenNotRotated()
    {
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.Method == HttpMethod.Get)
                return Json("""{"issuer":"https://auth.development.veloti.me/realms/velotime","authorization_endpoint":"https://auth.development.veloti.me/realms/velotime/protocol/openid-connect/auth","token_endpoint":"https://auth.development.veloti.me/realms/velotime/protocol/openid-connect/token"}""");
            var form = QueryHelpers.ParseQuery("?" + await request.Content!.ReadAsStringAsync());
            Assert.Equal("refresh_token", form["grant_type"].ToString());
            Assert.Equal("refresh-secret", form["refresh_token"].ToString());
            return Json("""{"access_token":"new-access","expires_in":300,"token_type":"Bearer"}""");
        }));
        var tokens = await new SignIn(http, TextWriter.Null).RefreshAsync(
            new Tokens("old", "refresh-secret", DateTimeOffset.UtcNow), CancellationToken.None);
        Assert.Equal("new-access", tokens.AccessToken);
        Assert.Equal("refresh-secret", tokens.RefreshToken);
        Assert.True(tokens.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(4));
    }

    private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(value, Encoding.UTF8, "application/json")
    };

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}

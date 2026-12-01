using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace VeloTime.LiveFeed.TestApp;

internal sealed record Tokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);

internal interface ISignIn
{
    Task<Tokens> LoginAsync(CancellationToken cancellationToken);
    Task<Tokens> RefreshAsync(Tokens tokens, CancellationToken cancellationToken);
}

internal sealed class SignIn(HttpClient http, TextWriter output, Action<string>? openBrowser = null) : ISignIn
{
    private const string Issuer = "https://auth.development.veloti.me/realms/velotime";
    private const string ClientId = "velotime-apps";
    private Discovery? discovery;

    public async Task<Tokens> LoginAsync(CancellationToken cancellationToken)
    {
        var metadata = await DiscoverAsync(cancellationToken);
        var verifier = RandomString();
        var state = RandomString();
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var result = new TaskCompletionSource<Callback>(TaskCreationOptions.RunContinuationsAsynchronously);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var callback = builder.Build();
        callback.MapGet("/callback", (HttpContext context) =>
        {
            var query = context.Request.Query;
            if (query["state"].Count != 1 || query["state"].ToString() != state)
                return Results.Text("Invalid sign-in state.", statusCode: 400);

            var code = query["code"].ToString();
            var error = query["error"].ToString();
            if (query["code"].Count > 1 || query["error"].Count > 1 ||
                (string.IsNullOrEmpty(code) == string.IsNullOrEmpty(error)))
                return Results.Text("Invalid sign-in response.", statusCode: 400);
            result.TrySetResult(new Callback(code, error));
            return Results.Text("Sign-in response received. You can close this tab.");
        });
        await callback.StartAsync(cancellationToken);
        var address = callback.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
            .Addresses.Single();
        var redirect = $"{address}/callback";
        var url = $"{metadata.AuthorizationEndpoint}?response_type=code&client_id={ClientId}&scope=openid" +
                  $"&redirect_uri={Uri.EscapeDataString(redirect)}&state={state}&code_challenge={challenge}&code_challenge_method=S256";
        await output.WriteLineAsync($"Sign in using this URL:\n{url}");
        try
        {
            if (openBrowser is not null) openBrowser(url);
            else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            await output.WriteLineAsync("Browser could not be opened; paste the URL into a browser on this machine.");
        }

        var response = await result.Task.WaitAsync(TimeSpan.FromMinutes(3), cancellationToken);
        if (!string.IsNullOrEmpty(response.Error))
            throw new InvalidOperationException($"Sign-in was rejected: {response.Error}");
        return await ExchangeAsync(metadata.TokenEndpoint, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = ClientId, ["code"] = response.Code,
            ["redirect_uri"] = redirect, ["code_verifier"] = verifier
        }, null, cancellationToken);
    }

    public async Task<Tokens> RefreshAsync(Tokens tokens, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(tokens.RefreshToken))
            throw new InvalidOperationException("No refresh token was returned; sign in again.");
        var metadata = await DiscoverAsync(cancellationToken);
        return await ExchangeAsync(metadata.TokenEndpoint, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = ClientId, ["refresh_token"] = tokens.RefreshToken
        }, tokens.RefreshToken, cancellationToken);
    }

    private async Task<Discovery> DiscoverAsync(CancellationToken cancellationToken)
    {
        if (discovery is not null) return discovery;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await http.GetAsync($"{Issuer}/.well-known/openid-configuration", timeout.Token);
        response.EnsureSuccessStatusCode();
        var metadata = await response.Content.ReadFromJsonAsync<Discovery>(timeout.Token)
            ?? throw new InvalidOperationException("OIDC discovery returned no metadata.");
        if (metadata.Issuer != Issuer || !IsIssuerEndpoint(metadata.AuthorizationEndpoint) || !IsIssuerEndpoint(metadata.TokenEndpoint))
            throw new InvalidOperationException("OIDC discovery returned unexpected issuer or endpoints.");
        return discovery = metadata;
    }

    private async Task<Tokens> ExchangeAsync(string endpoint, Dictionary<string, string> form, string? previousRefreshToken,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await http.PostAsync(endpoint, new FormUrlEncodedContent(form), timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Token request failed (HTTP {(int)response.StatusCode}); sign in again.");
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(timeout.Token)
            ?? throw new InvalidOperationException("Token response was empty.");
        if (string.IsNullOrEmpty(token.AccessToken) || token.ExpiresIn <= 0 ||
            !string.Equals(token.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Token response was invalid.");
        return new Tokens(token.AccessToken, token.RefreshToken ?? previousRefreshToken, DateTimeOffset.UtcNow.AddSeconds(token.ExpiresIn));
    }

    private static bool IsIssuerEndpoint(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host == "auth.development.veloti.me" && uri.Port == 443 && string.IsNullOrEmpty(uri.UserInfo);

    private static string RandomString() => Base64Url(RandomNumberGenerator.GetBytes(32));
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private sealed record Callback(string Code, string Error);
    private sealed record Discovery(
        [property: JsonPropertyName("issuer")] string Issuer,
        [property: JsonPropertyName("authorization_endpoint")] string AuthorizationEndpoint,
        [property: JsonPropertyName("token_endpoint")] string TokenEndpoint);
    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("token_type")] string TokenType);
}

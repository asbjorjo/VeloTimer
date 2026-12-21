using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;

namespace VeloTime.Mcp.Test;

/// <summary>
/// Phase 2 (docs/mcp-server-plan.md "Signing in"): Protected Resource Metadata naming Keycloak, Keycloak tokens for
/// this server only (audience and scope), and the rider reads sent with the token Keycloak exchanged for the caller's,
/// never with the caller's own token.
/// </summary>
public sealed class McpOAuthTests : IClassFixture<McpOAuthTests.Factory>
{
    private const string Issuer = "https://auth.example.net/realms/velotime";
    private const string Resource = "https://mcp.example.net/";
    private const string ApiAudience = "https://example.net";
    private static readonly Guid Rider = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly SymmetricSecurityKey Key = new(new byte[32]) { KeyId = "test" };
    private readonly Factory factory;

    public McpOAuthTests(Factory factory) => this.factory = factory;

    private static string Token(string audience = Resource, string scope = "openid velotime-mcp", Guid? subject = null) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Subject = new ClaimsIdentity([new Claim("sub", (subject ?? Rider).ToString()), new Claim("scope", scope)]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
        });

    [Fact]
    public async Task ProtectedResourceMetadataNamesKeycloak()
    {
        using var http = factory.CreateClient();
        using var metadata = JsonDocument.Parse(await http.GetStringAsync("/.well-known/oauth-protected-resource"));
        Assert.Equal(Resource, metadata.RootElement.GetProperty("resource").GetString());
        Assert.Equal([Issuer], metadata.RootElement.GetProperty("authorization_servers").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("velotime-mcp", metadata.RootElement.GetProperty("scopes_supported").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task UnsignedCallersAreSentToTheMetadata()
    {
        using var response = await PostToolsListAsync(null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("resource_metadata=", response.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task APersonalTokenThatCannotBeCheckedIsNotSentToSignIn()
    {
        await using var down = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IPersonalTokenResolver, McpServerTests.UnavailableTokenResolver>()));
        using var http = down.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", PersonalTokenFormat.Format(Guid.NewGuid(), "secret"));
        using var response = await http.PostAsJsonAsync("/", new { }, CancellationToken.None);
        McpServerTests.AssertUnavailable(response);
    }

    [Fact]
    public async Task OnlyTokensForThisServerWithItsScopeGetIn()
    {
        Assert.Equal(HttpStatusCode.OK, (await PostToolsListAsync(Token())).StatusCode);
        // A token for the APIs (or anything else) is not a token for this server.
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostToolsListAsync(Token(audience: ApiAudience))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostToolsListAsync(Token(scope: "openid profile"))).StatusCode);
    }

    [Fact]
    public async Task RiderReadsUseTheExchangedTokenOnly()
    {
        var subject = Guid.NewGuid();
        var token = Token(subject: subject);
        await using var client = await ConnectAsync(token);
        for (var i = 0; i < 2; i++)
        {
            var result = await client.CallToolAsync("list_sessions", new Dictionary<string, object?>(), cancellationToken: CancellationToken.None);
            Assert.NotEqual(true, result.IsError);
        }
        var calls = factory.Statistics.Calls.Where(c => c.Path == $"/api/statistics/riders/{subject:D}/riding-sessions").ToList();
        Assert.Equal(2, calls.Count);
        Assert.All(calls, call => Assert.Equal($"Bearer exchanged-{token.GetHashCode()}", call.Authorization));
        // One exchange: the API token is kept until shortly before it ends.
        var exchange = Assert.Single(factory.Keycloak.Requests, r => r["subject_token"] == token);
        Assert.Equal("urn:ietf:params:oauth:grant-type:token-exchange", exchange["grant_type"]);
        Assert.Equal("velotime.mcp.server", exchange["client_id"]);
        Assert.Equal("exchange-secret", exchange["client_secret"]);
    }

    [Fact]
    public async Task AFailedExchangeIsAToolError()
    {
        await using var client = await ConnectAsync(Token(subject: Factory.Refused));
        var result = await client.CallToolAsync("list_sessions", new Dictionary<string, object?>(), cancellationToken: CancellationToken.None);
        Assert.True(result.IsError);
        Assert.DoesNotContain(factory.Statistics.Calls, c => c.Path.Contains(Factory.Refused.ToString("D"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnEndedSignInAsksTheRiderToSignInAgain()
    {
        await using var client = await ConnectAsync(Token(subject: Factory.Ended));
        var result = await client.CallToolAsync("list_sessions", new Dictionary<string, object?>(), cancellationToken: CancellationToken.None);
        Assert.True(result.IsError);
        Assert.Contains("Sign in to VeloTime again", string.Concat(result.Content.OfType<TextContentBlock>().Select(b => b.Text)));
    }

    private async Task<McpClient> ConnectAsync(string token)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
        }, http, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: CancellationToken.None);
    }

    private async Task<HttpResponseMessage> PostToolsListAsync(string? token)
    {
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/")
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list", @params = new { } })
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await http.SendAsync(request, CancellationToken.None);
    }

    public sealed class Factory : WebApplicationFactory<Program>
    {
        public static readonly Guid Refused = Guid.Parse("00000000-0000-0000-0000-0000000000bf");
        public static readonly Guid Ended = Guid.Parse("00000000-0000-0000-0000-0000000000be");
        public McpServerTests.FakeStatistics Statistics { get; } = new();
        public FakeKeycloak Keycloak { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Mcp:OAuth:Resource", Resource);
            builder.UseSetting("Mcp:OAuth:ClientSecret", "exchange-secret");
            builder.UseSetting("ConnectionStrings:keycloak", Issuer);
            builder.ConfigureServices(services =>
            {
                services.AddHttpClient(VeloTimeApis.StatisticsRider).ConfigurePrimaryHttpMessageHandler(() => Statistics);
                services.AddHttpClient(VeloTimeApis.StatisticsPublic).ConfigurePrimaryHttpMessageHandler(() => Statistics);
                services.AddHttpClient(ApiTokenExchange.ClientName).ConfigurePrimaryHttpMessageHandler(() => Keycloak);
                services.PostConfigure<JwtBearerOptions>(McpOAuthOptions.Scheme, options =>
                {
                    // Keycloak's signing keys, without fetching its metadata.
                    var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                    configuration.SigningKeys.Add(Key);
                    options.Configuration = configuration;
                    options.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                    options.RequireHttpsMetadata = false;
                });
            });
        }
    }

    /// <summary>Keycloak's token endpoint: exchanges any token except the refused rider's.</summary>
    public sealed class FakeKeycloak : HttpMessageHandler
    {
        public ConcurrentBag<Dictionary<string, string>> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = (await request.Content!.ReadAsStringAsync(cancellationToken)).Split('&')
                .Select(pair => pair.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));
            Requests.Add(form);
            if (request.RequestUri!.AbsolutePath != "/realms/velotime/protocol/openid-connect/token")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            var subject = new JsonWebToken(form["subject_token"]).Subject;
            if (subject == Factory.Refused.ToString())
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            if (subject == Factory.Ended.ToString())
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant", error_description = "Session not active" }) };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { access_token = $"exchanged-{form["subject_token"].GetHashCode()}", expires_in = 300, token_type = "Bearer" })
            };
        }
    }
}

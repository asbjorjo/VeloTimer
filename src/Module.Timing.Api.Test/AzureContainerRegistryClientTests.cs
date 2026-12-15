using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>The Resource Manager calls behind agent registry logins (docs/agent-registry-access-plan.md).</summary>
public sealed class AzureContainerRegistryClientTests
{
    private const string Registry = RegistryTimingApiFactory.ResourceId;
    private const string Token = Registry + "/tokens/agent-0123";

    [Fact]
    public async Task CreatesTheTokenOnTheScopeMapAndWaitsUntilItIsProvisioned()
    {
        var handler = new ScriptedHandler(
            Respond(HttpStatusCode.Created, TokenJson("Creating")),
            Respond(HttpStatusCode.OK, TokenJson("Creating")),
            Respond(HttpStatusCode.OK, TokenJson("Succeeded", password: ("password1", "2027-12-15T12:00:00+00:00"))));
        var client = Client(handler);

        var token = await client.PutTokenAsync("agent-0123", Registry + "/scopeMaps/agents-pull", CancellationToken.None);

        Assert.Equal(Token, token.Id);
        Assert.True(token.Enabled);
        Assert.Equal(new DateTime(2027, 12, 15, 12, 0, 0, DateTimeKind.Utc), Assert.Single(token.Passwords).ExpiresAtUtc);
        var put = handler.Requests[0];
        Assert.Equal(HttpMethod.Put, put.Method);
        Assert.Equal($"https://management.azure.com{Token}?api-version=2023-07-01", put.Uri);
        Assert.Equal("Bearer arm-token", put.Authorization);
        using var body = JsonDocument.Parse(put.Body!);
        Assert.Equal(Registry + "/scopeMaps/agents-pull", body.RootElement.GetProperty("properties").GetProperty("scopeMapId").GetString());
        Assert.Equal("enabled", body.RootElement.GetProperty("properties").GetProperty("status").GetString());
    }

    [Fact]
    public async Task GeneratesAPasswordThroughTheAsyncOperation()
    {
        const string location = "https://management.azure.com/subscriptions/x/providers/Microsoft.ContainerRegistry/locations/swedencentral/operationResults/op1?api-version=2023-07-01";
        var accepted = Respond(HttpStatusCode.Accepted, "");
        accepted.Headers.Location = new Uri(location);
        // Generated per run: a fixed password literal next to a user name reads as a leaked credential to secret scanners.
        var generated = Guid.NewGuid().ToString("N");
        var handler = new ScriptedHandler(accepted, Respond(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            username = "agent-0123",
            passwords = new[] { new { name = "password2", value = generated, expiry = "2027-12-15T12:00:00Z", creationTime = "2026-12-15T12:00:00Z" } }
        })));

        var password = await Client(handler).GeneratePasswordAsync(Token, "password2", new DateTime(2027, 12, 15, 12, 0, 0, DateTimeKind.Utc), CancellationToken.None);

        Assert.Equal(generated, password.Value);
        Assert.Equal("password2", password.Name);
        Assert.Equal($"https://management.azure.com{Registry}/generateCredentials?api-version=2023-07-01", handler.Requests[0].Uri);
        using var body = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal(Token, body.RootElement.GetProperty("tokenId").GetString());
        Assert.Equal("password2", body.RootElement.GetProperty("name").GetString());
        Assert.Equal(location, handler.Requests[1].Uri);
    }

    [Fact]
    public async Task NeverSendsTheAzureTokenOutsideResourceManager()
    {
        var accepted = Respond(HttpStatusCode.Accepted, "");
        accepted.Headers.Location = new Uri("https://attacker.example/operation");
        var handler = new ScriptedHandler(accepted);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Client(handler).GeneratePasswordAsync(Token, "password1", DateTime.UtcNow.AddDays(1), CancellationToken.None));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task MissingTokensAreNullAndDeletesWaitUntilGone()
    {
        var handler = new ScriptedHandler(
            Respond(HttpStatusCode.NotFound, """{"error":{"code":"ResourceNotFound"}}"""),
            Respond(HttpStatusCode.Accepted, ""),
            Respond(HttpStatusCode.OK, TokenJson("Deleting")),
            Respond(HttpStatusCode.NotFound, ""));
        var client = Client(handler);

        Assert.Null(await client.GetTokenAsync("agent-0123", CancellationToken.None));
        await client.DeleteTokenAsync("agent-0123", CancellationToken.None);
        Assert.Equal(HttpMethod.Delete, handler.Requests[1].Method);
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task RefusalsCarryTheStatusCode()
    {
        var handler = new ScriptedHandler(Respond(HttpStatusCode.Forbidden, """{"error":{"code":"AuthorizationFailed"}}"""));
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(handler).GetTokenAsync("agent-0123", CancellationToken.None));
        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Contains("AuthorizationFailed", exception.Message);
    }

    private static AzureContainerRegistryClient Client(ScriptedHandler handler) =>
        new(new HttpClient(handler), new StaticCredential(), RegistryTimingApiFactory.Settings, new InstantTime());

    private static string TokenJson(string state, (string Name, string Expiry)? password = null)
    {
        var passwords = password is { } p ? new[] { new { name = p.Name, expiry = p.Expiry } } : [];
        return JsonSerializer.Serialize(new
        {
            id = Token,
            name = "agent-0123",
            properties = new
            {
                scopeMapId = Registry + "/scopeMaps/agents-pull",
                status = "enabled",
                provisioningState = state,
                credentials = new { passwords },
            },
        });
    }

    private static HttpResponseMessage Respond(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed record SentRequest(HttpMethod Method, string Uri, string? Authorization, string? Body);

    private sealed class ScriptedHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new(responses);
        public List<SentRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new SentRequest(request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return _responses.Dequeue();
        }
    }

    private sealed class StaticCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("arm-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>Polling waits pass at once.</summary>
    private sealed class InstantTime : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }
}

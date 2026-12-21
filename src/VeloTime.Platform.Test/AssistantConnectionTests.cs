using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using VeloTime.WebUI.Mud.Services;
using Keycloak = VeloTime.WebUI.Keycloak;

namespace VeloTime.Platform.Test;

/// <summary>Account → Security "Connected assistants" (docs/mcp-server-plan.md, phase 4) over the Keycloak account API.</summary>
public sealed class AssistantConnectionTests
{
    [Fact]
    public async Task Connection_reads_the_mcp_client_consent_and_offline_access()
    {
        var handler = new KeycloakAccountHandler(HttpStatusCode.OK, """
            [
              { "clientId": "account-console", "inUse": true, "offlineAccess": false },
              { "clientId": "velotime-mcp", "inUse": false, "offlineAccess": true,
                "consent": { "createdDate": 1766300400000, "lastUpdatedDate": 1766304000000, "grantedScopes": [] } }
            ]
            """);
        var service = Service(handler, "https://mcp.example.test/");

        var connection = await service.GetAssistantConnectionAsync(CancellationToken.None);

        Assert.Equal("GET /velotime/account/applications", handler.Requests.Single());
        Assert.True(connection.Connected);
        Assert.True(connection.OfflineAccess);
        Assert.False(connection.InUse);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1766300400000), connection.ConnectedSince);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1766304000000), connection.UpdatedAt);
        Assert.Equal("https://mcp.example.test/", connection.ServerUrl);
        Assert.Equal("velotime-mcp", connection.ClientId);
    }

    [Fact]
    public async Task Connection_without_the_mcp_client_is_not_connected()
    {
        var handler = new KeycloakAccountHandler(HttpStatusCode.OK, """[{ "clientId": "account-console", "inUse": true }]""");

        var connection = await Service(handler, url: null).GetAssistantConnectionAsync(CancellationToken.None);

        Assert.False(connection.Connected);
        Assert.False(connection.OfflineAccess);
        Assert.Null(connection.ConnectedSince);
        Assert.Null(connection.ServerUrl);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Disconnect_removes_the_mcp_client_consent(HttpStatusCode status)
    {
        var handler = new KeycloakAccountHandler(status, "");

        await Service(handler, url: null).DisconnectAssistantsAsync(CancellationToken.None);

        Assert.Equal("DELETE /velotime/account/applications/velotime-mcp/consent", handler.Requests.Single());
        // Without it Keycloak routes the request to the account console, which answers a DELETE with 405.
        Assert.Equal("application/json", handler.Accepts.Single());
    }

    [Fact]
    public async Task Disconnect_reports_other_failures()
    {
        var handler = new KeycloakAccountHandler(HttpStatusCode.Forbidden, "");

        await Assert.ThrowsAnyAsync<Exception>(() =>
            Service(handler, url: null).DisconnectAssistantsAsync(CancellationToken.None));
    }

    private static ProfileService Service(KeycloakAccountHandler handler, string? url)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://keycloak/") };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Mcp:Url"] = url })
            .Build();
        return new ProfileService(new Keycloak.KeycloakClient(http), new WebUiCacheTestHost().Cache, configuration);
    }

    private sealed class KeycloakAccountHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string> Accepts { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            Accepts.Add(string.Join(",", request.Headers.Accept));
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}

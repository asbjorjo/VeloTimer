using System.Net;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using VeloTime.WebUI.Mud.Services;
using Directory = VeloTime.WebUI.KeycloakAdmin;

namespace VeloTime.Platform.Test;

/// <summary>
/// The user directory (Keycloak admin API) is read with the frontend's service account, never the signed-in user's
/// token: administrators hold Access grants, not Keycloak roles (api/access-contract.md "User directory").
/// </summary>
public sealed class WebUiUserDirectoryTests
{
    [Fact]
    public async Task Keycloak_admin_client_sends_the_user_directory_service_token()
    {
        var requests = new List<HttpRequestMessage>();
        string? requestedClient = null;
        using var factory = new WebApplicationFactory<DisplayPreferenceService>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:cache", "127.0.0.1:1,abortConnect=false,connectTimeout=100");
            builder.ConfigureTestServices(services =>
            {
                foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IHostedService)).ToArray())
                    services.Remove(descriptor);
                foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IClientCredentialsTokenManager)).ToArray())
                    services.Remove(descriptor);
                services.AddSingleton(PlatformServiceTests.TestProxy.Create<IClientCredentialsTokenManager>((method, args) =>
                {
                    Assert.Equal(nameof(IClientCredentialsTokenManager.GetAccessTokenAsync), method.Name);
                    requestedClient = args[0]!.ToString();
                    return (TokenResult<ClientCredentialsToken>)new ClientCredentialsToken
                    {
                        AccessToken = AccessToken.Parse("directory-token"),
                        AccessTokenType = AccessTokenType.Parse("Bearer"),
                        Expiration = DateTimeOffset.UtcNow.AddHours(1),
                        ClientId = ClientId.Parse("velotime.webui.directory"),
                        Scope = null,
                        DPoPJsonWebKey = null,
                    };
                }));
                foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IUserTokenManager)).ToArray())
                    services.Remove(descriptor);
                services.AddSingleton(PlatformServiceTests.TestProxy.Create<IUserTokenManager>((method, _) =>
                    throw new InvalidOperationException("The user directory must not use the signed-in user's token.")));
                services.ConfigureAll<HttpClientFactoryOptions>(options =>
                    options.HttpMessageHandlerBuilderActions.Add(handler => handler.PrimaryHandler = new Capture(requests)));
            });
        });

        using var scope = factory.Services.CreateScope();
        var keycloak = scope.ServiceProvider.GetRequiredService<Directory.IKeycloakAdminClient>();
        var id = Guid.NewGuid();
        var account = await keycloak.UsersGET2Async(false, "velotime", id.ToString());

        Assert.Equal(id.ToString(), account.Id);
        Assert.Equal("velotime.webui.directory", requestedClient);
        var request = Assert.Single(requests);
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal("directory-token", request.Headers.Authorization?.Parameter);
    }

    private sealed class Capture(List<HttpRequestMessage> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            requests.Add(request);
            var id = request.RequestUri!.Segments[^1].TrimEnd('/');
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"id":"{{id}}","username":"rider"}""", System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }
}

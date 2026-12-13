using System.Net;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using VeloTime.Module.Common.Azure;

namespace VeloTime.Workers.Test;

/// <summary>Keycloak-brokered Azure identity (docs/azure-workload-identity-plan.md) without Keycloak or Entra.</summary>
public sealed class AzureFederatedIdentityTests : IDisposable
{
    private const string Realm = "https://auth.example.test/realms/velotime";
    private const string SasConnection = "Endpoint=sb://velotime-test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=a2V5";
    private readonly string _tokenPath = Path.GetTempFileName();

    public void Dispose() => File.Delete(_tokenPath);

    private IConfiguration Configuration(bool identity, bool realm = true, string? fullyQualifiedNamespace = "velotime-test.servicebus.windows.net")
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:MessageBus"] = SasConnection,
            [MessageBusConnection.NamespaceKey] = fullyQualifiedNamespace,
        };
        if (realm) values["ConnectionStrings:keycloak"] = Realm + "/";
        if (identity)
        {
            values["AzureIdentity:TenantId"] = "tenant";
            values["AzureIdentity:ClientId"] = "managed-identity";
            values["AzureIdentity:KeycloakClientId"] = "velotime.azure.statistics-processor";
            values["AzureIdentity:TokenPath"] = _tokenPath;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Fact]
    public void WithoutIdentitySettingsTheSasConnectionStringStaysInUse()
    {
        Assert.Null(AzureIdentitySettings.From(Configuration(identity: false)));

        var connection = MessageBusConnection.From(Configuration(identity: false));

        Assert.False(connection.UsesIdentity);
        Assert.True(connection.IsConfigured);
        Assert.Equal(SasConnection, connection.SettingsValue);
        Assert.Equal("velotime-test.servicebus.windows.net", connection.CreateClient().FullyQualifiedNamespace);
    }

    [Fact]
    public void IdentityNeedsTheNamespaceToReplaceTheConnectionString()
    {
        Assert.False(MessageBusConnection.From(Configuration(identity: true, fullyQualifiedNamespace: null)).UsesIdentity);

        var connection = MessageBusConnection.From(Configuration(identity: true));

        Assert.True(connection.UsesIdentity);
        Assert.IsType<ClientAssertionCredential>(connection.Credential);
        // SlimMessageBus validation needs a non-empty ConnectionString; the client comes from ClientFactory.
        Assert.Equal("velotime-test.servicebus.windows.net", connection.SettingsValue);
        Assert.Equal("velotime-test.servicebus.windows.net", connection.CreateClient().FullyQualifiedNamespace);
    }

    [Fact]
    public void SettingsDeriveTheTokenEndpointFromTheRealmAndRequireIt()
    {
        var settings = AzureIdentitySettings.From(Configuration(identity: true));

        Assert.NotNull(settings);
        Assert.Equal(new Uri(Realm + "/protocol/openid-connect/token"), settings.KeycloakTokenEndpoint);
        Assert.Null(settings.KeycloakScope);
        Assert.Throws<InvalidOperationException>(() => AzureIdentitySettings.From(Configuration(identity: true, realm: false)));
    }

    [Fact]
    public async Task ExchangeSendsTheCurrentServiceAccountTokenAsAClientAssertion()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"access_token":"keycloak-token","expires_in":600}""");
        var settings = AzureIdentitySettings.From(Configuration(identity: true))!;
        await File.WriteAllTextAsync(_tokenPath, "first\n");
        Assert.Equal("keycloak-token", await AzureFederatedIdentity.ExchangeAsync(settings, new HttpClient(handler), CancellationToken.None));
        // The kubelet rotates the projected token; the next exchange reads the new one.
        await File.WriteAllTextAsync(_tokenPath, "rotated");
        await AzureFederatedIdentity.ExchangeAsync(settings, new HttpClient(handler), CancellationToken.None);

        Assert.Equal(settings.KeycloakTokenEndpoint, handler.Uri);
        Assert.Equal(2, handler.Forms.Count);
        Assert.Equal("client_credentials", handler.Forms[0]["grant_type"]);
        Assert.Equal("velotime.azure.statistics-processor", handler.Forms[0]["client_id"]);
        Assert.Equal("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", handler.Forms[0]["client_assertion_type"]);
        Assert.Equal("first", handler.Forms[0]["client_assertion"]);
        Assert.Equal("rotated", handler.Forms[1]["client_assertion"]);
        Assert.False(handler.Forms[0].ContainsKey("scope"));
    }

    [Fact]
    public async Task ExchangeRequestsTheConfiguredAzureScope()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"access_token":"keycloak-token","expires_in":600}""");
        var settings = AzureIdentitySettings.From(Configuration(identity: true))! with { KeycloakScope = "velotime.azure.statistics-processor" };
        await File.WriteAllTextAsync(_tokenPath, "token");

        await AzureFederatedIdentity.ExchangeAsync(settings, new HttpClient(handler), CancellationToken.None);

        Assert.Equal("velotime.azure.statistics-processor", handler.Forms[0]["scope"]);
    }

    [Fact]
    public async Task ARefusedExchangeIsAnUnavailableCredential()
    {
        var settings = AzureIdentitySettings.From(Configuration(identity: true))!;
        await File.WriteAllTextAsync(_tokenPath, "token");
        var handler = new RecordingHandler(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""");

        await Assert.ThrowsAsync<CredentialUnavailableException>(() =>
            AzureFederatedIdentity.ExchangeAsync(settings, new HttpClient(handler), CancellationToken.None));
    }

    private sealed class RecordingHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }
        public List<Dictionary<string, string>> Forms { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            Forms.Add(form.Split('&').Select(pair => pair.Split('=', 2))
                .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' '))));
            return new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        }
    }
}

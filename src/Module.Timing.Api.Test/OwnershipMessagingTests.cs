using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using IMasterMessageBus = SlimMessageBus.Host.IMasterMessageBus;
using SlimMessageBus.Host.AzureServiceBus;
using VeloTime.Module.Timing.Api;

namespace VeloTime.Module.Timing.Api.Test;

public sealed class OwnershipMessagingTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingConnectionFailsExplicitly(string? connectionString)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:MessageBus"] = connectionString });
        var exception = Assert.Throws<InvalidOperationException>(() => builder.AddOwnershipMessaging());
        Assert.Contains("ConnectionStrings:MessageBus is required", exception.Message);
    }

    [Fact]
    public async Task IdentityConfigurationReplacesTheConnectionString()
    {
        var tokenPath = Path.GetTempFileName();
        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MessageBus:FullyQualifiedNamespace"] = "velotime-test.servicebus.windows.net",
                ["AzureIdentity:TenantId"] = "tenant",
                ["AzureIdentity:ClientId"] = "managed-identity",
                ["AzureIdentity:KeycloakClientId"] = "velotime.azure.timing-api",
                ["AzureIdentity:TokenPath"] = tokenPath,
                ["ConnectionStrings:keycloak"] = "https://identity.test.invalid/realms/velotime",
            });
            builder.AddOwnershipMessaging();
            await using var provider = builder.Services.BuildServiceProvider();
            var bus = Assert.IsType<ServiceBusMessageBus>(provider.GetRequiredService<IMasterMessageBus>());
            var settings = bus.ProviderSettings;
            Assert.Equal("velotime-test.servicebus.windows.net", settings.ConnectionString);
            await using var client = settings.ClientFactory(provider, settings);
            Assert.Equal("velotime-test.servicebus.windows.net", client.FullyQualifiedNamespace);
        }
        finally
        {
            File.Delete(tokenPath);
        }
    }
}

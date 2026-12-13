using Duende.AccessTokenManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using VeloTime.Module.Common.Keycloak;

namespace VeloTime.Workers.Test;

public sealed class ServiceAccountClientAssertionTests
{
    private const string ClientName = "velotime.statistics.processor";

    [Fact]
    public async Task TokenPathSendsTheServiceAccountTokenInsteadOfTheSecret()
    {
        var tokenPath = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(tokenPath, "first-token\n");
            await using var provider = Build(new Dictionary<string, string?>
            {
                [ServiceAccountClientAssertion.TokenPathKey] = tokenPath,
                ["ConnectionStrings:keycloak"] = "https://identity.test.invalid/realms/velotime",
            });

            var client = provider.GetRequiredService<IOptionsMonitor<ClientCredentialsClient>>().Get(ClientName);
            Assert.Null(client.ClientSecret);
            var service = Assert.IsType<ServiceAccountClientAssertion>(provider.GetRequiredService<IClientAssertionService>());
            var assertion = await service.GetClientAssertionAsync(ClientCredentialsClientName.Parse(ClientName));
            Assert.Equal("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", assertion!.Type);
            Assert.Equal("first-token", assertion.Value);

            // The kubelet rotates the projected token: every request reads it again.
            await File.WriteAllTextAsync(tokenPath, "second-token");
            Assert.Equal("second-token", (await service.GetClientAssertionAsync())!.Value);
        }
        finally
        {
            File.Delete(tokenPath);
        }
    }

    [Fact]
    public async Task WithoutATokenPathTheSecretStays()
    {
        Environment.SetEnvironmentVariable("CLIENT_SECRET", "statistics-secret");
        try
        {
            await using var provider = Build(new Dictionary<string, string?>
            {
                ["ConnectionStrings:keycloak"] = "https://identity.test.invalid/realms/velotime",
            });
            var client = provider.GetRequiredService<IOptionsMonitor<ClientCredentialsClient>>().Get(ClientName);
            Assert.Equal("statistics-secret", client.ClientSecret?.ToString());
            Assert.IsNotType<ServiceAccountClientAssertion>(provider.GetRequiredService<IClientAssertionService>());
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLIENT_SECRET", null);
        }
    }

    private static ServiceProvider Build(Dictionary<string, string?> settings)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddModuleIdentity(ClientName);
        return builder.Services.BuildServiceProvider();
    }
}

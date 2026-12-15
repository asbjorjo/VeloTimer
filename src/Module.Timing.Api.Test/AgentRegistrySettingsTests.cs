using Microsoft.Extensions.Configuration;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Api.Test;

public sealed class AgentRegistrySettingsTests
{
    [Fact]
    public void MissingRegistryMeansNotConfigured() => Assert.Null(AgentRegistrySettings.From(Configuration([])));

    [Fact]
    public void ReadsTheVaultValuesWithDefaults()
    {
        var settings = AgentRegistrySettings.From(Configuration(new()
        {
            ["AgentRegistry:ResourceId"] = RegistryTimingApiFactory.ResourceId,
            ["AgentRegistry:LoginServer"] = "velotimeagents.azurecr.io",
            // Key Vault refuses empty values, so an empty image list arrives as a blank.
            ["AgentRegistry:Repositories"] = " ",
        }))!;

        Assert.Equal("agent-", settings.TokenPrefix);
        Assert.Equal("agents-pull", settings.ScopeMapName);
        Assert.Equal(TimeSpan.FromDays(365), settings.PasswordLifetime);
        Assert.Empty(settings.Repositories);
        Assert.Equal(RegistryTimingApiFactory.ResourceId + "/scopeMaps/agents-pull", settings.ScopeMapId);
    }

    [Theory]
    [InlineData("agent-dev-", true)]
    [InlineData("a-", true)]
    [InlineData("agent-dev", false)]
    [InlineData("Agent-", false)]
    [InlineData("a-very-long-environment-prefix-", false)]
    public void TokenPrefixesKeepTokenNamesValid(string prefix, bool valid)
    {
        var configuration = Configuration(new()
        {
            ["AgentRegistry:ResourceId"] = RegistryTimingApiFactory.ResourceId,
            ["AgentRegistry:LoginServer"] = "velotimeagents.azurecr.io",
            ["AgentRegistry:TokenPrefix"] = prefix,
        });

        if (valid)
        {
            var name = AgentRegistryAccessService.TokenName(AgentRegistrySettings.From(configuration)!.TokenPrefix, Guid.NewGuid());
            Assert.InRange(name.Length, 5, 50);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => AgentRegistrySettings.From(configuration));
        }
    }

    [Fact]
    public void NextSlotReplacesAnExpiringPasswordBeforeOneThatNeverExpires()
    {
        var created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal("password2", AgentRegistryAccessService.NextSlot([new("password1", created, null)]));
        Assert.Equal("password2", AgentRegistryAccessService.NextSlot(
            [new("password1", created, null), new("password2", created, created.AddDays(1))]));
        Assert.Equal("password1", AgentRegistryAccessService.NextSlot(
            [new("password1", created, created.AddDays(1)), new("password2", created, created.AddDays(2))]));
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}

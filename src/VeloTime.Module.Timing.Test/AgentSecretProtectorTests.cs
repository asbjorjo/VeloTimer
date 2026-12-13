using Microsoft.Extensions.Configuration;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Test;

public sealed class AgentSecretProtectorTests
{
    private static readonly string KeyA = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
    private static readonly string KeyB = Convert.ToBase64String(Enumerable.Range(101, 32).Select(i => (byte)i).ToArray());

    private static AgentSecretProtector Protector(string? key, params string[] previous)
    {
        var settings = new Dictionary<string, string?> { [AgentSecretProtector.KeySetting] = key };
        for (var i = 0; i < previous.Length; i++) settings[$"{AgentSecretProtector.PreviousKeysSetting}:{i}"] = previous[i];
        return new AgentSecretProtector(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }

    [Fact]
    public void Protect_RoundTripsAndBindsTheValueToItsAgentAndSetting()
    {
        var protector = Protector(KeyA);
        var installation = Guid.NewGuid();
        var sealedValue = protector.Protect(installation, "legacy.connectionString", "Host=v1;Password=pw");
        Assert.StartsWith("v1:", sealedValue);
        Assert.DoesNotContain("Password", sealedValue);
        Assert.NotEqual(sealedValue, protector.Protect(installation, "legacy.connectionString", "Host=v1;Password=pw"));
        Assert.Equal("Host=v1;Password=pw", protector.Unprotect(installation, "legacy.connectionString", sealedValue));
        Assert.Throws<AgentSecretStorageUnavailableException>(() => protector.Unprotect(Guid.NewGuid(), "legacy.connectionString", sealedValue));
        Assert.Throws<AgentSecretStorageUnavailableException>(() => protector.Unprotect(installation, "x2.password", sealedValue));
    }

    [Fact]
    public void Rotation_KeepsEarlierValuesReadableFromPreviousKeys()
    {
        var installation = Guid.NewGuid();
        var old = Protector(KeyA).Protect(installation, "x2.password", "secret");
        Assert.Equal("secret", Protector(KeyB, KeyA).Unprotect(installation, "x2.password", old));
        Assert.Throws<AgentSecretStorageUnavailableException>(() => Protector(KeyB).Unprotect(installation, "x2.password", old));
    }

    [Fact]
    public void Unconfigured_RefusesToStoreAndRejectsBadKeys()
    {
        var protector = Protector(null);
        Assert.False(protector.IsConfigured);
        Assert.Throws<AgentSecretStorageUnavailableException>(() => protector.Protect(Guid.NewGuid(), "x2.password", "secret"));
        Assert.Throws<InvalidOperationException>(() => Protector(Convert.ToBase64String(new byte[16])));
        Assert.Throws<InvalidOperationException>(() => Protector("not base64!"));
    }
}

using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Test;

public class AgentTokenIssuerTests
{
    private const string Send = "Endpoint=sb://velotime.servicebus.windows.net/;SharedAccessKeyName=agent-token-send;SharedAccessKey=c2VuZA==";
    private const string Listen = "Endpoint=sb://velotime.servicebus.windows.net/;SharedAccessKeyName=agent-token-listen;SharedAccessKey=bGlzdGVu";

    [Fact]
    public void Issue_ScopesEachTokenToOneEntityWithItsOwnRule()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 2, 12, 0, 0, 500, TimeSpan.Zero));
        var tokens = new AgentTokenIssuer(Send, Listen, clock).Issue("x2-sola-dev");

        Assert.Equal("velotime.servicebus.windows.net", tokens.FullyQualifiedNamespace);
        Assert.Contains("sr=https%3A%2F%2Fvelotime.servicebus.windows.net%2Fvelotime-agent&", tokens.Send.Token);
        Assert.EndsWith("&skn=agent-token-send", tokens.Send.Token);
        Assert.Contains("sr=https%3A%2F%2Fvelotime.servicebus.windows.net%2Fvelotime-agent-control%2Fsubscriptions%2Fx2-sola-dev&", tokens.Listen.Token);
        Assert.EndsWith("&skn=agent-token-listen", tokens.Listen.Token);
        // Whole seconds, matching the token's se field.
        Assert.Equal(new DateTime(2026, 12, 2, 13, 0, 0, DateTimeKind.Utc), tokens.Send.ExpiresAtUtc);
        Assert.Contains($"&se={new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds()}&", tokens.Send.Token);
    }

    [Fact]
    public void BuildSignature_MatchesTheDocumentedAlgorithm()
    {
        // HMAC-SHA256 over "<url-encoded uri>\n<expiry>" with the key's UTF-8 bytes, base64, then URL-encoded.
        var token = AgentTokenIssuer.BuildSignature("https://ns.servicebus.windows.net/topic", "rule", "key",
            DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var expected = Convert.ToBase64String(System.Security.Cryptography.HMACSHA256.HashData("key"u8.ToArray(),
            System.Text.Encoding.UTF8.GetBytes("https%3A%2F%2Fns.servicebus.windows.net%2Ftopic\n1800000000")));
        Assert.Equal($"SharedAccessSignature sr=https%3A%2F%2Fns.servicebus.windows.net%2Ftopic&sig={System.Net.WebUtility.UrlEncode(expected)}&se=1800000000&skn=rule", token);
    }

    [Fact]
    public void Configuration_IsCheckedUpFront()
    {
        Assert.False(new AgentTokenIssuer(null, null).IsConfigured);
        Assert.False(new AgentTokenIssuer(Send, null).IsConfigured);
        Assert.Throws<InvalidOperationException>(() => new AgentTokenIssuer(null, null).Issue("agent"));
        Assert.Throws<InvalidOperationException>(() => new AgentTokenIssuer(Send,
            Listen.Replace("velotime.servicebus", "other.servicebus")));
        Assert.Throws<InvalidOperationException>(() => new AgentTokenIssuer(Send + ";EntityPath=velotime-agent", Listen));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

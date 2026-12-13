using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using VeloTime.Agent.Interface;

namespace VeloTime.Module.Timing.Service;

/// <summary>A Service Bus shared access signature and when it stops working.</summary>
public sealed record AgentSasToken(string Token, DateTime ExpiresAtUtc);

/// <summary>The tokens one agent needs: send on the agent topic, listen on its own control subscription.</summary>
public sealed record AgentTokens(string FullyQualifiedNamespace, AgentSasToken Send, AgentSasToken Listen);

/// <summary>
/// Signs short-lived Service Bus SAS tokens for enrolled agents (docs/agent-onboarding-plan.md, section 3). The keys
/// belong to two namespace rules, one with Send only and one with Listen only, configured as connection strings
/// <c>ConnectionStrings:AgentTokenSend</c> and <c>ConnectionStrings:AgentTokenListen</c>. The token's <c>sr</c>
/// scopes it to one entity: the agent topic, or the agent's own subscription on the control topic.
/// </summary>
public sealed class AgentTokenIssuer
{
    public const string SendConnectionName = "AgentTokenSend";
    public const string ListenConnectionName = "AgentTokenListen";
    /// <summary>The topic agents publish to.</summary>
    public const string AgentTopic = "velotime-agent";
    /// <summary>How long a token works (owner decision 2026-12-02); agents refresh at half-life.</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    private readonly SigningKey? _send;
    private readonly SigningKey? _listen;
    private readonly TimeProvider _time;

    public AgentTokenIssuer(IConfiguration configuration, TimeProvider? timeProvider = null)
        : this(configuration.GetConnectionString(SendConnectionName), configuration.GetConnectionString(ListenConnectionName), timeProvider)
    {
    }

    public AgentTokenIssuer(string? sendConnectionString, string? listenConnectionString, TimeProvider? timeProvider = null)
    {
        _send = SigningKey.Parse(sendConnectionString, SendConnectionName);
        _listen = SigningKey.Parse(listenConnectionString, ListenConnectionName);
        if (_send is not null && _listen is not null &&
            !string.Equals(_send.Namespace, _listen.Namespace, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{SendConnectionName} and {ListenConnectionName} must name the same Service Bus namespace.");
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The namespace host the tokens are for; null until configured.</summary>
    public string? FullyQualifiedNamespace => _send?.Namespace ?? _listen?.Namespace;

    /// <summary>False until both signing rules are configured; the token endpoint answers 503 meanwhile.</summary>
    public bool IsConfigured => _send is not null && _listen is not null;

    public AgentTokens Issue(string agentId)
    {
        if (_send is null || _listen is null)
            throw new InvalidOperationException("Agent token signing keys are not configured.");
        var expires = DateTimeOffset.FromUnixTimeSeconds((_time.GetUtcNow() + TokenLifetime).ToUnixTimeSeconds());
        return new AgentTokens(_send.Namespace,
            _send.Sign(AgentTopic, expires),
            _listen.Sign($"{AgentControl.Topic}/subscriptions/{agentId}", expires));
    }

    /// <summary>
    /// A token in the documented format: <c>SharedAccessSignature sr={uri}&amp;sig={signature}&amp;se={expiry}&amp;skn={rule}</c>,
    /// where the signature is the base64 HMAC-SHA256 of the URL-encoded resource URI, a newline and the expiry.
    /// </summary>
    public static string BuildSignature(string resourceUri, string keyName, string key, DateTimeOffset expiresAt)
    {
        var encodedResource = WebUtility.UrlEncode(resourceUri);
        var expiry = expiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),
            Encoding.UTF8.GetBytes(encodedResource + "\n" + expiry)));
        return $"SharedAccessSignature sr={encodedResource}&sig={WebUtility.UrlEncode(signature)}&se={expiry}&skn={WebUtility.UrlEncode(keyName)}";
    }

    private sealed record SigningKey(string Namespace, string KeyName, string Key)
    {
        public static SigningKey? Parse(string? connectionString, string name)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return null;
            var properties = ServiceBusConnectionStringProperties.Parse(connectionString);
            if (string.IsNullOrEmpty(properties.SharedAccessKeyName) || string.IsNullOrEmpty(properties.SharedAccessKey))
                throw new InvalidOperationException($"ConnectionStrings:{name} must carry SharedAccessKeyName and SharedAccessKey.");
            if (!string.IsNullOrEmpty(properties.EntityPath))
                throw new InvalidOperationException($"ConnectionStrings:{name} must be a namespace rule, not an entity rule.");
            return new SigningKey(properties.FullyQualifiedNamespace, properties.SharedAccessKeyName, properties.SharedAccessKey);
        }

        public AgentSasToken Sign(string entityPath, DateTimeOffset expiresAt) => new(
            BuildSignature($"https://{Namespace}/{entityPath}", KeyName, Key, expiresAt),
            expiresAt.UtcDateTime);
    }
}

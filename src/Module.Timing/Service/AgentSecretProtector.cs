using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace VeloTime.Module.Timing.Service;

/// <summary>Secret settings cannot be stored or read: <c>Agents:ConfigurationKey</c> is not set or does not match.</summary>
public sealed class AgentSecretStorageUnavailableException(string message) : Exception(message);

/// <summary>
/// Encrypts secret agent settings at rest with AES-256-GCM (docs/agent-remote-configuration-plan.md, section 3). The
/// key is <c>Agents:ConfigurationKey</c>, 32 random bytes in base64, kept in the vault; earlier keys stay readable
/// from <c>Agents:PreviousConfigurationKeys</c> while secrets are re-saved. The installation and setting are bound to
/// each ciphertext, so a value cannot be moved to another agent or setting.
/// </summary>
public sealed class AgentSecretProtector
{
    public const string KeySetting = "Agents:ConfigurationKey";
    public const string PreviousKeysSetting = "Agents:PreviousConfigurationKeys";
    private const string Prefix = "v1";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly (string Id, byte[] Key)? _current;
    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);

    public AgentSecretProtector(IConfiguration configuration)
    {
        if (Parse(configuration[KeySetting]) is { } current)
        {
            _current = current;
            _keys[current.Id] = current.Key;
        }
        foreach (var previous in configuration.GetSection(PreviousKeysSetting).GetChildren())
            if (Parse(previous.Value) is { } key) _keys.TryAdd(key.Id, key.Key);
    }

    /// <summary>Whether new secrets can be stored.</summary>
    public bool IsConfigured => _current is not null;

    private static (string Id, byte[] Key)? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        byte[] key;
        try
        {
            key = Convert.FromBase64String(value.Trim());
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{KeySetting} must be 32 random bytes in base64.");
        }
        if (key.Length != 32) throw new InvalidOperationException($"{KeySetting} must be 32 random bytes in base64.");
        return (Convert.ToHexStringLower(SHA256.HashData(key))[..8], key);
    }

    public string Protect(Guid installationId, string path, string plaintext)
    {
        var (id, key) = _current ?? throw new AgentSecretStorageUnavailableException(
            $"Secret settings cannot be stored until {KeySetting} is set on the Timing API.");
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var sealedBytes = new byte[NonceSize + plain.Length + TagSize];
        nonce.CopyTo(sealedBytes, 0);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, sealedBytes.AsSpan(NonceSize, plain.Length), sealedBytes.AsSpan(NonceSize + plain.Length), Associated(installationId, path));
        return $"{Prefix}:{id}:{Convert.ToBase64String(sealedBytes)}";
    }

    public string Unprotect(Guid installationId, string path, string ciphertext)
    {
        var parts = ciphertext.Split(':');
        if (parts.Length != 3 || parts[0] != Prefix)
            throw new AgentSecretStorageUnavailableException($"The stored value of {path} is not in a known format.");
        if (!_keys.TryGetValue(parts[1], out var key))
            throw new AgentSecretStorageUnavailableException($"The key that encrypted {path} ({parts[1]}) is not configured.");
        var sealedBytes = Convert.FromBase64String(parts[2]);
        var length = sealedBytes.Length - NonceSize - TagSize;
        if (length < 0) throw new AgentSecretStorageUnavailableException($"The stored value of {path} is damaged.");
        var plain = new byte[length];
        using var aes = new AesGcm(key, TagSize);
        try
        {
            aes.Decrypt(sealedBytes.AsSpan(0, NonceSize), sealedBytes.AsSpan(NonceSize, length),
                sealedBytes.AsSpan(NonceSize + length), plain, Associated(installationId, path));
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new AgentSecretStorageUnavailableException($"The stored value of {path} does not belong to this agent or is damaged.");
        }
        return Encoding.UTF8.GetString(plain);
    }

    private static byte[] Associated(Guid installationId, string path) => Encoding.UTF8.GetBytes($"{installationId:N}|{path}");
}

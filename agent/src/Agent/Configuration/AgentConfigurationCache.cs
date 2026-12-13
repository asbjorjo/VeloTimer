using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Storage;

namespace VeloTime.Agent.Configuration;

/// <summary>The last configuration the agent received, one row in <c>agent.configuration</c>.</summary>
public class AgentConfigurationCacheEntry
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public int Version { get; set; }
    /// <summary><c>v1:</c> and base64 of nonce, ciphertext and tag: AES-GCM over the configuration JSON.</summary>
    public required string Payload { get; set; }
    public DateTime SavedAtUtc { get; set; }
}

/// <summary>
/// Keeps the last configuration so the agent starts when the platform cannot be reached. Secrets are in it, so the
/// whole configuration is encrypted with a key derived from the agent secret: a copy of the database without the
/// identity row reveals nothing, and a re-enrolled agent simply starts without a cache.
/// </summary>
internal class AgentConfigurationCache(Func<AgentDbContext> contexts, string agentSecret, TimeProvider time)
{
    private const string Prefix = "v1:";

    public virtual async Task<AgentConfigurationV1?> LoadAsync(CancellationToken cancellationToken)
    {
        await using var db = contexts();
        var entry = await db.ConfigurationCache.AsNoTracking().SingleOrDefaultAsync(x => x.Id == AgentConfigurationCacheEntry.SingletonId, cancellationToken);
        return entry is null ? null : Unprotect(entry.Payload, agentSecret);
    }

    public virtual async Task SaveAsync(AgentConfigurationV1 configuration, CancellationToken cancellationToken)
    {
        await using var db = contexts();
        var entry = await db.ConfigurationCache.SingleOrDefaultAsync(x => x.Id == AgentConfigurationCacheEntry.SingletonId, cancellationToken);
        if (entry is null) db.ConfigurationCache.Add(entry = new AgentConfigurationCacheEntry { Payload = "" });
        entry.Version = configuration.Version;
        entry.Payload = Protect(configuration, agentSecret);
        entry.SavedAtUtc = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static string Protect(AgentConfigurationV1 configuration, string agentSecret)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(configuration);
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        using (var aes = new AesGcm(Key(agentSecret), tag.Length)) aes.Encrypt(nonce, plain, cipher, tag);
        return Prefix + Convert.ToBase64String([.. nonce, .. cipher, .. tag]);
    }

    /// <summary>Null when the payload was written with another agent secret or is damaged.</summary>
    internal static AgentConfigurationV1? Unprotect(string payload, string agentSecret)
    {
        if (!payload.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        try
        {
            var bytes = Convert.FromBase64String(payload[Prefix.Length..]);
            var nonceSize = AesGcm.NonceByteSizes.MaxSize;
            var tagSize = AesGcm.TagByteSizes.MaxSize;
            if (bytes.Length < nonceSize + tagSize) return null;
            var plain = new byte[bytes.Length - nonceSize - tagSize];
            using (var aes = new AesGcm(Key(agentSecret), tagSize))
                aes.Decrypt(bytes.AsSpan(0, nonceSize), bytes.AsSpan(nonceSize, plain.Length), bytes.AsSpan(bytes.Length - tagSize), plain);
            return JsonSerializer.Deserialize<AgentConfigurationV1>(plain);
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static byte[] Key(string agentSecret) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(agentSecret), 32, info: "VeloTime.Agent.ConfigurationCache"u8.ToArray());
}

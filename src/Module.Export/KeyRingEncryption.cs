using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.DependencyInjection;

namespace VeloTime.Module.Export;

/// <summary>
/// The key that encrypts the Data Protection key ring at rest (<c>Export:KeyRingKey</c>, 32 random bytes in base64,
/// from the vault). The ring lives in the <c>export</c> schema next to the tokens it protects, so without this a
/// database dump alone would reveal every rider's Strava tokens.
/// </summary>
public sealed class KeyRingKey
{
    public const string Setting = "Export:KeyRingKey";

    public KeyRingKey(byte[] value)
    {
        if (value.Length != 32) throw new ArgumentException($"{Setting} must be 32 bytes in base64.", nameof(value));
        Value = value;
    }

    internal byte[] Value { get; }

    public static KeyRingKey Parse(string base64)
    {
        try
        {
            return new KeyRingKey(Convert.FromBase64String(base64));
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"{KeyRingKey.Setting} must be 32 bytes in base64.", exception);
        }
    }
}

/// <summary><c>Export:KeyRingKey</c> from configuration: required outside Development, optional (plain ring) locally.</summary>
public sealed class KeyRingKeySource(Microsoft.Extensions.Configuration.IConfiguration configuration,
    Microsoft.Extensions.Hosting.IHostEnvironment environment)
{
    private readonly Lazy<KeyRingKey?> key = new(() => configuration[KeyRingKey.Setting] is { Length: > 0 } value
        ? KeyRingKey.Parse(value)
        : Microsoft.Extensions.Hosting.HostEnvironmentEnvExtensions.IsDevelopment(environment)
            ? null
            : throw new InvalidOperationException($"Set {KeyRingKey.Setting} (32 random bytes in base64) to encrypt the Export key ring."));

    public KeyRingKey? Key => key.Value;
}

/// <summary>Encrypts each key ring entry with AES-GCM under <see cref="KeyRingKey"/>.</summary>
public sealed class KeyRingXmlEncryptor(KeyRingKey key) : IXmlEncryptor
{
    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        var plaintext = System.Text.Encoding.UTF8.GetBytes(plaintextElement.ToString(SaveOptions.DisableFormatting));
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        var ciphertext = new byte[plaintext.Length];
        using (var aes = new AesGcm(key.Value, tag.Length)) aes.Encrypt(nonce, plaintext, ciphertext, tag);
        var element = new XElement("encryptedKey",
            new XComment(" Encrypted with Export:KeyRingKey (AES-256-GCM). "),
            new XElement("value", Convert.ToBase64String([.. nonce, .. tag, .. ciphertext])));
        return new EncryptedXmlInfo(element, typeof(KeyRingXmlDecryptor));
    }
}

/// <summary>Reads entries written by <see cref="KeyRingXmlEncryptor"/>; Data Protection creates it with the service provider.</summary>
public sealed class KeyRingXmlDecryptor(IServiceProvider services) : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement)
    {
        var key = services.GetService<KeyRingKeySource>()?.Key
            ?? throw new InvalidOperationException($"The key ring is encrypted but {KeyRingKey.Setting} is not set.");
        var data = Convert.FromBase64String((string?)encryptedElement.Element("value")
            ?? throw new CryptographicException("The encrypted key has no value."));
        var nonceSize = AesGcm.NonceByteSizes.MaxSize;
        var tagSize = AesGcm.TagByteSizes.MaxSize;
        if (data.Length < nonceSize + tagSize) throw new CryptographicException("The encrypted key is too short.");
        var plaintext = new byte[data.Length - nonceSize - tagSize];
        using (var aes = new AesGcm(key.Value, tagSize))
            aes.Decrypt(data.AsSpan(0, nonceSize), data.AsSpan(nonceSize + tagSize), data.AsSpan(nonceSize, tagSize), plaintext);
        return XElement.Parse(System.Text.Encoding.UTF8.GetString(plaintext));
    }
}

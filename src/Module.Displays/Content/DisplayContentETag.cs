using System.Security.Cryptography;
using System.Text.Json;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.Module.Displays.Content;

/// <summary>Strong ETag over the composed content, excluding GeneratedAtUtc (so an unchanged screen gets 304).</summary>
public static class DisplayContentETag
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Compute(DisplayContentDTO content)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(content with { GeneratedAtUtc = default }, Json);
        return $"\"{Convert.ToHexStringLower(SHA256.HashData(bytes))[..32]}\"";
    }

    /// <summary>If-None-Match uses the weak comparison (RFC 9110 13.1.2): a W/ prefix is ignored; "*" matches.</summary>
    public static bool Matches(IEnumerable<string?> ifNoneMatch, string etag)
    {
        foreach (var header in ifNoneMatch)
        {
            if (string.IsNullOrWhiteSpace(header)) continue;
            foreach (var raw in header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (raw == "*") return true;
                var candidate = raw.StartsWith("W/", StringComparison.Ordinal) ? raw[2..] : raw;
                if (string.Equals(candidate, etag, StringComparison.Ordinal)) return true;
            }
        }
        return false;
    }
}

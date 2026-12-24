using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace VeloTime.Module.Displays.Interface;

/// <summary>
/// The addresses and secret keys that open a facility's info screens: parsing and normalising what an admin typed, and
/// the check of one viewer. Shared by the API, the admin editor and the WebUI.
/// </summary>
public static class DisplayNetworks
{
    /// <summary>Error code: a private address (such as 192.168.1.20), which VeloTime never sees.</summary>
    public const string Private = "private_address";
    /// <summary>Error code: the range covers so many addresses that it would not restrict anything.</summary>
    public const string TooWide = "too_wide";

    /// <summary>Most entries one facility may have.</summary>
    public const int Maximum = 20;
    /// <summary>Widest accepted ranges, as prefix lengths.</summary>
    public const int MinimumPrefixV4 = 8, MinimumPrefixV6 = 16;
    /// <summary>Key characters: lowercase letters and digits that are hard to mix up, for TV on-screen keyboards.</summary>
    public const string KeyAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    public const int KeyLength = 10;
    /// <summary>Query parameter that carries the key in screen links.</summary>
    public const string KeyParameter = "k";

    private static readonly IPNetwork[] PrivateNetworks = new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16",
        "::/127", "fc00::/7", "fe80::/10"
    }.Select(IPNetwork.Parse).ToArray();

    /// <summary>Parses a single address or a CIDR range; host bits after the prefix are cleared.</summary>
    public static bool TryParse(string? text, out IPNetwork network)
    {
        network = default;
        var parts = (text ?? "").Trim().Split('/');
        if (parts.Length > 2 || !TryParseAddress(parts[0], out var address)) return false;
        var bits = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var prefix = bits;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix > bits)) return false;
        var bytes = address.GetAddressBytes();
        for (var bit = prefix; bit < bits; bit++) bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        network = new(new IPAddress(bytes), prefix);
        return true;
    }

    private static bool TryParseAddress(string text, [NotNullWhen(true)] out IPAddress? address)
    {
        // IPAddress also reads "10.1" and "1"; an admin who typed that meant something else.
        address = null;
        if (text.Contains('%') || text.Contains('[') || (!text.Contains(':') && text.Count(c => c == '.') != 3)) return false;
        if (!IPAddress.TryParse(text, out var parsed)) return false;
        address = Canonical(parsed);
        return true;
    }

    /// <summary>The address as IPv4 when it is an IPv4 address inside IPv6 (<c>::ffff:203.0.113.7</c>).</summary>
    public static IPAddress Canonical(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>True for addresses that are never a visitor's own on the internet: private, link-local, carrier NAT, loopback.</summary>
    public static bool IsPrivate(IPAddress address) => PrivateNetworks.Any(range => range.Contains(Canonical(address)));

    /// <summary>
    /// Trims, normalises and removes repeated entries and empty lines. Errors are keyed <c>networks[i]</c> by the
    /// index in <paramref name="entries"/>.
    /// </summary>
    public static IReadOnlyList<string> Normalize(IReadOnlyList<string>? entries, out IReadOnlyDictionary<string, string[]> errors)
    {
        var found = new Dictionary<string, string[]>(StringComparer.Ordinal);
        errors = found;
        var result = new List<string>();
        for (var i = 0; i < (entries?.Count ?? 0); i++)
        {
            if (string.IsNullOrWhiteSpace(entries![i])) continue;
            var error = !TryParse(entries[i], out var network) ? DisplayRules.Invalid
                : network.PrefixLength < (network.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? MinimumPrefixV4 : MinimumPrefixV6) ? TooWide
                : IsPrivate(network.BaseAddress) ? Private
                : null;
            if (error is not null) { found[$"networks[{i}]"] = [error]; continue; }
            var text = Text(network);
            if (!result.Contains(text)) result.Add(text);
        }
        if (result.Count > Maximum) found["networks"] = [DisplayRules.TooMany];
        return result;
    }

    /// <summary>A single address without its prefix, else CIDR notation.</summary>
    private static string Text(IPNetwork network) =>
        network.PrefixLength == network.BaseAddress.GetAddressBytes().Length * 8 ? network.BaseAddress.ToString() : network.ToString();

    /// <summary>
    /// The entry that covers a viewer's network: the address itself for IPv4, its /64 for IPv6, where every device has an
    /// address of its own and changes it.
    /// </summary>
    public static string OwnNetwork(string address) =>
        TryParse(address + (address.Contains(':') ? "/64" : ""), out var network) ? Text(network) : address;

    /// <summary>Whether any of <paramref name="networks"/> holds the address. Unreadable entries match nothing.</summary>
    public static bool Contains(IEnumerable<string> networks, IPAddress? address) =>
        address is not null && networks.Any(entry => TryParse(entry, out var network) && network.Contains(Canonical(address)));

    public static string CreateKey() => RandomNumberGenerator.GetString(KeyAlphabet, KeyLength);

    /// <summary>Whether the text has the form of a key, so it is safe to repeat in a link.</summary>
    public static bool IsKey(string? key) => key is { Length: KeyLength } && key.All(c => KeyAlphabet.Contains(c));

    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}

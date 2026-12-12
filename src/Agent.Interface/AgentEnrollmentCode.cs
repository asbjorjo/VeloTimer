using System.Text;

namespace VeloTime.Agent.Interface;

/// <summary>
/// The enrollment code format (docs/agent-remote-configuration-plan.md, section 1): <c>VT1.&lt;API root&gt;.&lt;secret&gt;</c>,
/// where the API root is base64url without padding and the secret is the one-time code Timing hashes. The address is
/// not secret; it tells the agent where to enroll, so an operator sets only the agent ID and this one value. A bare
/// secret (<c>VT-ABCDE-…</c>, codes from an API without <c>Agents:EnrollmentApiUrl</c>) has no address.
/// </summary>
public static class AgentEnrollmentCode
{
    public const string Prefix = "VT1.";

    /// <summary>Builds a code that carries <paramref name="apiRoot"/>.</summary>
    public static string Create(Uri apiRoot, string secret) =>
        Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(apiRoot.AbsoluteUri)).TrimEnd('=').Replace('+', '-').Replace('/', '_')
        + "." + secret;

    /// <summary>
    /// Splits a code into its API root (null for a bare secret) and secret. Throws <see cref="FormatException"/> when a
    /// <c>VT1.</c> code is damaged.
    /// </summary>
    public static (Uri? ApiRoot, string Secret) Parse(string code)
    {
        var trimmed = code.Trim();
        if (!trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return (null, trimmed);
        var parts = trimmed[Prefix.Length..].Split('.');
        if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
            throw new FormatException("The enrollment code is incomplete. Copy the whole code from Admin, including both dots.");
        string address;
        try
        {
            var base64 = parts[0].Replace('-', '+').Replace('_', '/');
            address = Encoding.UTF8.GetString(Convert.FromBase64String(base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=')));
        }
        catch (FormatException exception)
        {
            throw new FormatException("The enrollment code is damaged: its API address cannot be read. Copy the whole code from Admin.", exception);
        }
        if (!Uri.TryCreate(address, UriKind.Absolute, out var root) || (root.Scheme != Uri.UriSchemeHttps && root.Scheme != Uri.UriSchemeHttp))
            throw new FormatException("The enrollment code is damaged: its API address is not an http(s) address. Copy the whole code from Admin.");
        return (root, parts[1]);
    }

    /// <summary>
    /// Whether an agent may send its secret to <paramref name="apiRoot"/>: <c>https</c>, or <c>http</c> only for
    /// <c>localhost</c> and dotless hosts (cluster service names), so a mistyped or altered code cannot send it in clear text.
    /// </summary>
    public static bool IsSafeAddress(Uri apiRoot) =>
        apiRoot.Scheme == Uri.UriSchemeHttps
        || (apiRoot.Scheme == Uri.UriSchemeHttp
            && (apiRoot.IsLoopback || (apiRoot.HostNameType == UriHostNameType.Dns && !apiRoot.Host.Contains('.'))));
}

using System.Text.RegularExpressions;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// URL paths that carry a credential, such as the Strava webhook key (<c>/webhooks/strava/{key}</c>), which Strava
/// can only send in the callback URL. Traces record these paths with the secret segment replaced.
/// </summary>
public static partial class SecretPaths
{
    public const string Placeholder = "{key}";

    /// <summary>The path with its secret segment replaced, or null when the path carries no secret.</summary>
    public static string? Redact(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var redacted = StravaWebhook().Replace(path, "${prefix}" + Placeholder);
        return ReferenceEquals(redacted, path) || redacted == path ? null : redacted;
    }

    [GeneratedRegex(@"(?<prefix>/webhooks/strava/)[^/?#]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StravaWebhook();
}

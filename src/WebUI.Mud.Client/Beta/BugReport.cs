using System.Text.RegularExpressions;

namespace VeloTime.WebUI.Mud.Client.Beta;

/// <summary>
/// Address of the bug report form (.github/ISSUE_TEMPLATE/bug-report.yml) with what VeloTime already knows filled in.
/// Issues are public, so nothing here may point to a person: ids, invite tokens and query strings are left out.
/// </summary>
public static partial class BugReport
{
    public const string Template = "bug-report.yml";
    private const string NewIssue = "https://github.com/asbjorjo/VeloTimer/issues/new";
    /// <summary>GitHub refuses very long addresses, and the browser reports its own name.</summary>
    private const int MaxBrowserLength = 400;

    public static string Url(BetaFeature feature, string address, string version, string language, string? browser)
    {
        (string Id, string? Value)[] fields =
        [
            ("template", Template),
            ("title", $"{feature.Name}: "),
            ("feature", feature.Name),
            ("page", Page(address)),
            ("version", $"{version} ({language})"),
            ("browser", browser is { Length: > MaxBrowserLength } ? browser[..MaxBrowserLength] : browser),
        ];
        return $"{NewIssue}?{string.Join('&', fields.Where(field => !string.IsNullOrEmpty(field.Value)).Select(field => $"{field.Id}={Uri.EscapeDataString(field.Value!)}"))}";
    }

    /// <summary>The page's address with only the plain words of its path; anything else could identify someone.</summary>
    public static string Page(string address)
    {
        var uri = new Uri(address);
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var words = segments.Select((segment, index) => index > 0 && segments[index - 1] == "join" || !Word().IsMatch(segment) ? "…" : segment);
        return $"{uri.GetLeftPart(UriPartial.Authority)}/{string.Join('/', words)}";
    }

    [GeneratedRegex("^[a-z]+(-[a-z]+)*$")]
    private static partial Regex Word();
}

using System.Text.RegularExpressions;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Beta;

/// <summary>
/// The addresses in a bug report. A report is private, so it keeps the ids an administrator needs to find the session or
/// team. The GitHub issue made from it is public, so that address leaves out everything that could point to a person.
/// </summary>
public static partial class BugReportLinks
{
    public const string Template = "bug-report.yml";
    private const string NewIssue = "https://github.com/asbjorjo/VeloTimer/issues/new";
    /// <summary>GitHub refuses addresses longer than about 8 KB.</summary>
    private const int MaxLength = 7_500;

    /// <summary>
    /// The GitHub issue form (.github/ISSUE_TEMPLATE/bug-report.yml) filled in from a report, without the reporter's name.
    /// The reporter's text is left out when it is too long for an address; the administrator then pastes it.
    /// </summary>
    public static string IssueUrl(BugReportDTO report) => IssueUrl(report, out _);

    /// <param name="textLeftOut">Whether the administrator has to paste the reporter's text.</param>
    public static string IssueUrl(BugReportDTO report, out bool textLeftOut)
    {
        (string Id, string? Value)[] known =
        [
            ("template", Template),
            ("title", $"{report.Feature}: "),
            ("feature", report.Feature),
            ("page", PublicPage(report.Page)),
            ("version", $"{report.Version} ({report.Language})"),
            ("browser", report.Browser),
        ];
        var full = Url([.. known, ("what-happened", report.WhatHappened), ("steps", report.Steps)]);
        textLeftOut = full.Length > MaxLength;
        return textLeftOut ? Url(known) : full;
    }

    private static string Url(IEnumerable<(string Id, string? Value)> fields) =>
        $"{NewIssue}?{string.Join('&', fields.Where(field => !string.IsNullOrEmpty(field.Value)).Select(field => $"{field.Id}={Uri.EscapeDataString(field.Value!)}"))}";

    /// <summary>The page's address for the report itself: all of it except invite tokens, which would let the reader in.</summary>
    public static string PrivatePage(string address)
    {
        var uri = new Uri(address);
        var page = Page(uri, _ => true) + uri.Query;
        return page.Length > BugReportLimits.MaximumPageLength ? page[..BugReportLimits.MaximumPageLength] : page;
    }

    /// <summary>The page's address with only the plain words of its path; anything else could identify someone.</summary>
    public static string PublicPage(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? Page(uri, segment => Word().IsMatch(segment)) : "";

    private static string Page(Uri uri, Func<string, bool> keep)
    {
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var shown = segments.Select((segment, index) =>
            index > 0 && segments[index - 1].Equals("join", StringComparison.OrdinalIgnoreCase) || !keep(segment) ? "…" : segment);
        return $"{uri.GetLeftPart(UriPartial.Authority)}/{string.Join('/', shown)}";
    }

    [GeneratedRegex("^[a-z]+(-[a-z]+)*$")]
    private static partial Regex Word();
}

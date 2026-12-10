using System.Text.RegularExpressions;

namespace VeloTime.Platform.Test;

/// <summary>
/// A table ignores width, height and overflow, so a screen-reader-only class on the table itself still lays it out
/// at full width: on phones the hidden chart tables widened /me and /admin and the page scrolled sideways.
/// Hidden tables go inside a hidden wrapper instead.
/// </summary>
public sealed partial class HiddenTableOverflowTests
{
    [Fact]
    public void HiddenTables_AreWrapped_NotHiddenThemselves()
    {
        var root = RepositoryRoot();
        var client = Path.Combine(root, "src", "WebUI.Mud.Client");
        var offenders = Directory.EnumerateFiles(client, "*.razor", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (file, line, index)))
            .Where(entry => HiddenTable().IsMatch(entry.line))
            .Select(entry => $"{Path.GetRelativePath(root, entry.file)}:{entry.index + 1}: {entry.line.Trim()}")
            .ToList();

        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData("<table class=\"mud-sr-only\">")]
    [InlineData("<table class=\"vt-visually-hidden\">")]
    [InlineData("<MudSimpleTable Class=\"x mud-sr-only\">")]
    public void HiddenTablePattern_CatchesHiddenTables(string line) => Assert.Matches(HiddenTable(), line);

    [Fact]
    public void HiddenTablePattern_AllowsWrappedTables() => Assert.DoesNotMatch(HiddenTable(), "<div class=\"vt-visually-hidden\"><table>");

    [GeneratedRegex(@"<(table|Mud\w*Table)\b[^>]*\b(class|Class)=""[^""]*\b(mud-sr-only|vt-visually-hidden)\b")]
    private static partial Regex HiddenTable();

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln")))
                return directory.FullName;
        throw new InvalidOperationException("Could not locate the repository.");
    }
}

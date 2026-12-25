using System.Text.RegularExpressions;

namespace VeloTime.Platform.Test;

/// <summary>
/// The HTTP API page of the reference site lists the services by name, since a static page cannot find them itself.
/// </summary>
public sealed partial class ReferenceSiteTests
{
    [Fact]
    public void HttpApiPage_ListsEveryApiProject()
    {
        var root = RepositoryRoot();
        var expected = Directory.GetDirectories(Path.Combine(root, "src"), "Module.*.Api")
            .Select(path => Path.GetFileName(path).Split('.')[1])
            .Order(StringComparer.Ordinal);

        var page = File.ReadAllText(Path.Combine(root, "docs", "reference", "api", "index.html"));
        var actual = ServiceName().Matches(ServiceList().Match(page).Groups["names"].Value)
            .Select(match => match.Groups["name"].Value)
            .Order(StringComparer.Ordinal);

        Assert.Equal(expected, actual);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("VeloTimer.sln not found above the test output.");
    }

    [GeneratedRegex(@"const services = \[(?<names>[^\]]*)\]")]
    private static partial Regex ServiceList();

    [GeneratedRegex("'(?<name>[^']+)'")]
    private static partial Regex ServiceName();
}

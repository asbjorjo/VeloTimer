using System.Text.Json;
using System.Text.RegularExpressions;

namespace VeloTime.Platform.Test;

/// <summary>
/// The release and code reference workflows build <c>VeloTimer.Release.slnf</c>, the solution without its test
/// projects. A project missing from it would silently not be published.
/// </summary>
public sealed partial class ReleaseSolutionFilterTests
{
    [Fact]
    public void Filter_ListsEveryProjectExceptTheTests()
    {
        var root = RepositoryRoot();
        var expected = SolutionProject().Matches(File.ReadAllText(Path.Combine(root, "VeloTimer.sln")))
            .Select(match => match.Groups["path"].Value)
            .Where(path => !path.EndsWith(".Test.csproj", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

        using var filter = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "VeloTimer.Release.slnf")));
        var actual = filter.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray()
            .Select(project => project.GetString()!)
            .Order(StringComparer.Ordinal);

        Assert.Equal(expected, actual);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("VeloTimer.sln not found above the test output.");
    }

    [GeneratedRegex("\"(?<path>[^\"]+\\.csproj)\"")]
    private static partial Regex SolutionProject();
}

using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VeloTime.WebUI.Mud.Client.Layout;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Endpoints;

namespace VeloTime.Platform.Test;

/// <summary>docs/rider-overview-plan.md "New routes" and "Redirects" (phase 2).</summary>
public sealed partial class RiderRoutesTests
{
    private const string Id = "0000000c-0000-0000-0000-000000000001";

    [Theory]
    [InlineData("/sessions", null, "/me/sessions")]
    [InlineData("/sessions/", "?rider=" + Id, "/coach/riders/" + Id + "/sessions")]
    [InlineData("/sessions/" + Id, "?rider=" + Id + "&x=1", "/coach/riders/" + Id + "/sessions/" + Id + "?x=1")]
    [InlineData("/personal-bests", "?rider=" + Id, "/coach/riders/" + Id + "/personal-bests")]
    [InlineData("/live/squad", "?riders=a,b", "/coach/live?riders=a%2Cb")]
    [InlineData("/personal-bests", "", "/me/personal-bests")]
    [InlineData("/live", "?rider=" + Id, "/coach/riders/" + Id + "/live")]
    [InlineData("/live", "?rider=not-a-guid", "/me/live?rider=not-a-guid")]
    [InlineData("/transponders", null, "/me/transponders")]
    [InlineData("/transponders/" + Id, null, "/me/transponders/" + Id)]
    [InlineData("/profile", "?tab=linked", "/me/account?tab=linked")]
    public void Resolve_MapsOldPathsUnderMe_KeepingTheQuery(string path, string? query, string expected) =>
        Assert.Equal(expected, LegacyRiderRoutes.Resolve(path, query));

    [Theory]
    [InlineData("/sessions/not-a-guid")]
    [InlineData("/coach/live")]
    [InlineData("/me/sessions")]
    [InlineData("/")]
    public void Resolve_LeavesOtherPathsAlone(string path) => Assert.Null(LegacyRiderRoutes.Resolve(path));

    [Theory]
    [InlineData("/sessions?rider=" + Id, "/coach/riders/" + Id + "/sessions")]
    [InlineData("/live/squad", "/coach/live")]
    [InlineData("/sessions/" + Id, "/me/sessions/" + Id)]
    [InlineData("/personal-bests", "/me/personal-bests")]
    [InlineData("/live", "/me/live")]
    [InlineData("/transponders/" + Id, "/me/transponders/" + Id)]
    [InlineData("/profile?tab=security", "/me/account?tab=security")]
    public async Task Server_AnswersOldPathsWithPermanentRedirect(string path, string location)
    {
        await using var app = await CreateApp();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.Equal(location, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Server_DoesNotRedirectTheNewRoutes()
    {
        await using var app = await CreateApp();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/coach/live");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("me", AppArea.MyRiding)]
    [InlineData("me/sessions/" + Id, AppArea.MyRiding)]
    [InlineData("me/account?tab=privacy", AppArea.MyRiding)]
    [InlineData("coach", AppArea.MyRiding)]
    [InlineData("coach/riders/" + Id + "/sessions", AppArea.MyRiding)]
    [InlineData("admin/timing/transponders/" + Id, AppArea.Admin)]
    [InlineData("invite/abc", AppArea.Other)]
    public void AppAreas_TreatMeAsMyRiding(string path, AppArea area) => Assert.Equal(area, AppAreas.FromPath(path));

    [Fact]
    public void ClientLinks_UseTheNewRoutes()
    {
        var root = RepositoryRoot();
        var client = Path.Combine(root, "src", "WebUI.Mud.Client");
        var offenders = Directory.EnumerateFiles(client, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".razor") || file.EndsWith(".cs") || file.EndsWith(".json"))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (file, line, index)))
            .Where(entry => OldLink().IsMatch(entry.line))
            .Select(entry => $"{Path.GetRelativePath(root, entry.file)}:{entry.index + 1}: {entry.line.Trim()}")
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void OldLinkPattern_CatchesTheOldForms()
    {
        Assert.Matches(OldLink(), "<MudButton Href=\"sessions\">");
        Assert.Matches(OldLink(), "<a href=\"@($\"/transponders/{id}\")\">");
        Assert.Matches(OldLink(), "Navigation.NavigateTo(\"profile\");");
        Assert.Matches(OldLink(), "@page \"/personal-bests\"");
        Assert.Matches(OldLink(), "see [your sessions](/sessions)");
        Assert.DoesNotMatch(OldLink(), "<MudButton Href=\"@RiderRoutes.Sessions\">");
        Assert.Matches(OldLink(), "@page \"/live/squad\"");
        Assert.DoesNotMatch(OldLink(), "@page \"/coach/live\"");
        Assert.DoesNotMatch(OldLink(), "TestId=\"personal-bests\"");
    }

    private static async Task<WebApplication> CreateApp()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.UseRouting();
        app.UseAuthorization();
        app.MapLegacyRiderRouteEndpoints();
        await app.StartAsync();
        return app;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln")))
                return directory.FullName;
        throw new InvalidOperationException("Could not locate the repository.");
    }

    /// <summary>A link, navigation, page directive or markdown link that still points at a moved rider page.</summary>
    [GeneratedRegex("""(?:[Hh]ref="@?\(?\$?"?|NavigateTo\(\s*\$?"|@page\s+"|\]\()/?(?:sessions|personal-bests|transponders|profile|live)(?![\w-])""")]
    private static partial Regex OldLink();
}

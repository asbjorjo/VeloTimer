using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor.Services;
using VeloTime.WebUI.Mud.Client.Beta;
using VeloTime.WebUI.Mud.Client.Components;

namespace VeloTime.Platform.Test;

/// <summary>Features in testing: which pages show the banner, and what the bug report link gives away.</summary>
public sealed class BetaFeatureTests
{
    private const string Id = "0199a1b2-0000-7000-8000-000000000001";

    [Theory]
    [InlineData("me/teams", "Team pursuit")]
    [InlineData($"me/teams/{Id}/efforts?start=2026-12-31", "Team pursuit")]
    [InlineData("coach", "Coaching views")]
    [InlineData($"Coach/riders/{Id}/sessions", "Coaching views")]
    [InlineData("me/teamsters", null)]
    [InlineData("me/sessions", null)]
    [InlineData("", null)]
    public void ForPath_CoversAFeaturesPagesAndThoseBelow(string path, string? expected) =>
        Assert.Equal(expected, BetaFeatures.ForPath(path)?.Name);

    [Theory]
    [InlineData($"https://veloti.me/coach/riders/{Id}/race-pace?rider=me#top", "https://veloti.me/coach/riders/…/race-pace")]
    [InlineData("https://veloti.me/me/teams/join/onlyletters", "https://veloti.me/me/teams/join/…")]
    [InlineData("https://veloti.me/me/teams/Ab3_x-9", "https://veloti.me/me/teams/…")]
    [InlineData("https://veloti.me/", "https://veloti.me/")]
    public void Page_LeavesOutWhatCouldIdentifySomeone(string address, string expected) => Assert.Equal(expected, BugReport.Page(address));

    [Fact]
    public void Url_FillsInTheFieldsOfTheForm()
    {
        var url = new Uri(BugReport.Url(BetaFeatures.TeamPursuit, "https://veloti.me/me/teams", "2.19.0", "nb-NO", "Browser & more, 390 x 844 @3x"));
        Assert.Equal("https://github.com/asbjorjo/VeloTimer/issues/new", url.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal("Team pursuit", query["feature"]);
        Assert.Equal("https://veloti.me/me/teams", query["page"]);
        Assert.Equal("2.19.0 (nb-NO)", query["version"]);
        Assert.Equal("Browser & more, 390 x 844 @3x", query["browser"]);

        var form = File.ReadAllText(Path.Combine(RepositoryRoot(), ".github", "ISSUE_TEMPLATE", query["template"].ToString()));
        var ids = Regex.Matches(form, @"^\s+id: (\S+)\s*$", RegexOptions.Multiline).Select(match => match.Groups[1].Value).ToHashSet();
        Assert.All(query.Keys.Except(["template", "title"]), key => Assert.Contains(key, ids));
    }

    [Fact]
    public void Url_WithoutTheBrowser_HasNoBrowserField() =>
        Assert.DoesNotContain("browser=", BugReport.Url(BetaFeatures.Coaching, "https://veloti.me/coach", "2.19.0", "en", null));

    [Theory]
    [InlineData("me/teams", "en", "Team pursuit is still being tested")]
    [InlineData("coach", "nb-NO", "Trenervisningen er fortsatt under testing")]
    [InlineData("me/sessions", "en", null)]
    public async Task PageBanner_ShowsOnTheFeaturesPagesOnly(string path, string culture, string? expected)
    {
        var html = WebUtility.HtmlDecode(await RenderPageBanner(path, culture));
        if (expected is null) { Assert.DoesNotContain("beta-banner", html); return; }
        Assert.Contains(expected, html);
        Assert.Contains("template=bug-report.yml", html);
    }

    [Fact]
    public async Task EveryFeature_HasANameInBothLanguages()
    {
        foreach (var culture in new[] { "en", "nb-NO" })
            foreach (var feature in BetaFeatures.All)
                Assert.DoesNotContain(feature.NameKey, await Render<BetaBanner>("", culture, new() { [nameof(BetaBanner.Feature)] = feature }));
    }

    private static Task<string> RenderPageBanner(string path, string culture) => Render<BetaPageBanner>(path, culture, []);

    private static async Task<string> Render<T>(string path, string culture, Dictionary<string, object?> parameters) where T : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices();
        services.AddSingleton<NavigationManager>(new FixedNavigation(path));
        services.AddSingleton<Microsoft.JSInterop.IJSRuntime, NoJs>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            return await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters)).ConfigureAwait(false)).ToHtmlString());
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous; }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class FixedNavigation : NavigationManager
    {
        public FixedNavigation(string path) => Initialize("https://veloti.me/", "https://veloti.me/" + path);
    }

    private sealed class NoJs : Microsoft.JSInterop.IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => throw new Microsoft.JSInterop.JSException("No browser");
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }
}

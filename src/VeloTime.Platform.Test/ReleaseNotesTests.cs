using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.WebUI.Mud.Client.About;
using AboutPage = VeloTime.WebUI.Mud.Client.Pages.About.VeloTime;

namespace VeloTime.Platform.Test;

/// <summary>The user-facing "What's new" list on About VeloTime, read from WebUI.Mud.Client/About/ReleaseNotes.json.</summary>
public sealed class ReleaseNotesTests
{
    [Fact]
    public void EmbeddedNotes_AreNewestFirstWithOneEntryPerDay()
    {
        var releases = ReleaseNotes.All;
        Assert.NotEmpty(releases);
        Assert.Equal(releases.Select(r => r.Date).OrderDescending(), releases.Select(r => r.Date));
        Assert.Equal(releases.Count, releases.Select(r => r.Date).Distinct().Count());
    }

    [Fact]
    public void EmbeddedNotes_HaveEnglishAndNorwegianTextForEveryTitleAndItem()
    {
        foreach (var release in ReleaseNotes.All)
        {
            AssertBothLanguages(release.Title, $"title of {release.Date:yyyy-MM-dd}");
            Assert.NotEmpty(release.Items);
            foreach (var item in release.Items)
            {
                AssertBothLanguages(item, $"item in {release.Date:yyyy-MM-dd}");
                Assert.True(Enum.IsDefined(item.Audience));
            }
        }
    }

    [Theory]
    [InlineData("nb-NO", "nb")]
    [InlineData("nn-NO", "nb")]
    [InlineData("en", "en")]
    [InlineData("fr-FR", "en")]
    public void Text_PicksNorwegianForNorwegianCultures(string culture, string expected) =>
        Assert.Equal(expected, new ReleaseNoteText("en", "nb").For(CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void Parse_RejectsUnknownAudiencesAndSortsByDate()
    {
        const string json = """
            { "releases": [
              { "date": "2026-01-01", "title": { "en": "Old", "nb": "Gammel" }, "items": [ { "audience": "riders", "en": "a", "nb": "b" } ] },
              { "date": "2026-02-01", "title": { "en": "New", "nb": "Ny" }, "items": [ { "audience": "admins", "en": "c", "nb": "d" } ] }
            ] }
            """;
        var releases = ReleaseNotes.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)));
        Assert.Equal(["New", "Old"], releases.Select(r => r.Title.English));
        Assert.Equal(ReleaseNoteAudience.Admins, releases[0].Items[0].Audience);
        Assert.Equal("d", releases[0].Items[0].NorwegianBokmal);

        var unknown = json.Replace("\"riders\"", "\"pilots\"");
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ReleaseNotes.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(unknown))));
    }

    [Theory]
    [InlineData("en", "What&#x27;s new", "For facility admins")]
    [InlineData("nb-NO", "Hva er nytt", "For anleggsadministratorer")]
    public async Task AboutPage_ListsReleasesInTheUiLanguage(string culture, string heading, string adminLabel)
    {
        var html = await Render(culture);
        Assert.Contains("data-testid=\"app-version\"", html);
        Assert.Contains(heading, html);
        Assert.Contains(adminLabel, html);
        var latest = ReleaseNotes.All[0];
        Assert.Contains($"data-testid=\"release-{latest.Date:yyyy-MM-dd}\"", html);
        // Decode: the renderer and WebUtility encode non-ASCII letters (å) differently.
        Assert.Contains(latest.Title.For(CultureInfo.GetCultureInfo(culture)), WebUtility.HtmlDecode(html));
        // "Everyone" items carry no audience label.
        Assert.Contains("data-audience=\"everyone\"", html);
        Assert.Equal(ReleaseNotes.All.Sum(r => r.Items.Count(i => i.Audience != ReleaseNoteAudience.Everyone)),
            html.Split("vt-release-audience").Length - 1);
    }

    private static void AssertBothLanguages(ReleaseNoteText text, string where)
    {
        Assert.False(string.IsNullOrWhiteSpace(text.English), $"English text missing for {where}.");
        Assert.False(string.IsNullOrWhiteSpace(text.NorwegianBokmal), $"Norwegian text missing for {where}.");
        Assert.NotEqual(text.English, text.NorwegianBokmal);
    }

    private static async Task<string> Render(string culture)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            return await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<AboutPage>().ConfigureAwait(false)).ToHtmlString());
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous; }
    }
}

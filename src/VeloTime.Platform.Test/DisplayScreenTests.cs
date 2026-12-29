using System.Net;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components.Displays;
using VeloTime.WebUI.Mud.Displays;
using VeloTime.WebUI.Mud.Endpoints;

namespace VeloTime.Platform.Test;

/// <summary>Info screens: the DisplayFrame markup, formatting, the text markup and the WebUI screen/BFF routes.</summary>
public sealed class DisplayScreenTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 18, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Frame_RendersHeaderPanelsAndFooterInTheDisplayLanguageAndZone()
    {
        var html = await RenderFrame(DisplaySamples.Content(Now));

        Assert.Contains("class=\"vt-display vt-display-theme-light vt-display-layout-twocolumns", html);
        Assert.Contains("lang=\"en\"", html);
        Assert.Contains("<h1 class=\"vt-display-title\">Sola Arena</h1>", html);
        // 18:30 UTC is 19:30 in Oslo in November.
        Assert.Contains("<time class=\"vt-display-clock\" data-display-clock>19:30</time>", html);
        Assert.Contains("Updated <time data-display-updated>19:30:00</time>", html);
        Assert.Contains("/bff/displays/assets/" + DisplaySamples.LeftLogo, html);
        Assert.Equal(3, Count(html, "class=\"vt-display-sponsor\""));
        Assert.Contains("class=\"vt-display-mark\">VeloTime<", html);
        // The updated time leads the footer, before the footer text, sponsors and the VeloTime mark.
        var footer = html[html.IndexOf("<footer", StringComparison.Ordinal)..];
        Assert.True(footer.IndexOf("data-display-updated", StringComparison.Ordinal) < footer.IndexOf("vt-display-footer-text", StringComparison.Ordinal));
        Assert.True(footer.IndexOf("vt-display-sponsors", StringComparison.Ordinal) < footer.IndexOf("vt-display-mark", StringComparison.Ordinal));
        Assert.Contains("data-display-offline", html);
        // Latest results: configured columns, splits, new rows, km/h from m/s (250 m in 17.2 s = 52.3 km/h).
        Assert.Contains(">Rider<", html);
        Assert.Contains(">km/h<", html);
        Assert.Contains(">17.200<", html);
        Assert.Contains(">52.3<", html);
        Assert.Contains("8.400 · 8.800", WebUtility.HtmlDecode(html));
        Assert.Equal(2, Count(html, "vt-display-row-new"));
        Assert.Contains("vt-display-cell-clocktime", html);
        // Leaderboard: competition ranks, podium marks and the period.
        Assert.Contains("vt-display-podium-1", html);
        Assert.Equal(2, Count(html, "vt-display-podium-2"));
        Assert.DoesNotContain("vt-display-podium-3", html);
        Assert.Contains("<span class=\"vt-display-panel-period\">Today</span>", html);
        Assert.DoesNotContain("style=", html);
    }

    [Fact]
    public async Task Frame_BarStylesFollowTheHeaderAndFooterSettings()
    {
        var content = DisplaySamples.Content(Now, DisplayTheme.Dark);
        var standard = await RenderFrame(content);
        Assert.Contains("<header class=\"vt-display-header vt-display-bar-standard\">", standard);
        Assert.Contains("<footer class=\"vt-display-footer vt-display-bar-standard\">", standard);

        var styled = await RenderFrame(content with
        {
            Header = content.Header with { Style = DisplayBarStyle.Light },
            Footer = content.Footer with { Style = DisplayBarStyle.Dark }
        });
        Assert.Contains("<header class=\"vt-display-header vt-display-bar-light\">", styled);
        Assert.Contains("<footer class=\"vt-display-footer vt-display-bar-dark\">", styled);
        Assert.Contains("vt-display-theme-dark", styled);

        var css = await File.ReadAllTextAsync(Path.Combine(FindRepository(), "src", "Ui.Tokens", "wwwroot", "velotime-display.css"));
        Assert.Contains(".vt-display-header.vt-display-bar-light {", css);
        Assert.Contains(".vt-display-footer.vt-display-bar-light {", css);
    }

    [Fact]
    public async Task Frame_PageTitleReplacesTheHeaderTitleAndPagesWrap()
    {
        var content = DisplaySamples.Content(Now);
        var html = await RenderFrame(content, page: 1);
        Assert.Contains("<h1 class=\"vt-display-title\">This season</h1>", html);
        Assert.Contains("vt-display-layout-grid2x2", html);
        Assert.Contains("data-page=\"1\"", html);
        Assert.Contains("<h1 class=\"vt-display-title\">This season</h1>", await RenderFrame(content, page: 5));

        var titleImage = content with { Header = content.Header with { TitleAssetId = DisplaySamples.Poster } };
        var first = await RenderFrame(titleImage);
        Assert.Contains("class=\"vt-display-title-image\"", first);
        Assert.DoesNotContain("vt-display-title\"", first);
        Assert.DoesNotContain("vt-display-title-image", await RenderFrame(titleImage, page: 1));
    }

    [Fact]
    public async Task Frame_ShowsNorwegianStringsAndUnits()
    {
        var html = WebUtility.HtmlDecode(await RenderFrame(DisplaySamples.Content(Now, DisplayTheme.Dark, DisplayLanguage.NorwegianBokmal), page: 1));
        Assert.Contains("vt-display-theme-dark", html);
        Assert.Contains("lang=\"nb-NO\"", html);
        Assert.Contains(">Rytter<", html);
        Assert.Contains(">Runder<", html);
        Assert.Contains("Sesong 2026–2027", html);
        Assert.Contains("På banen nå", html);
        // 1 284.5 km of activity: whole kilometres over 100 km, as everywhere in VeloTime.
        Assert.Contains("1 285", html.Replace(" ", " "));
        Assert.DoesNotContain("284,5", html);
        Assert.Contains("Oppdatert ", html);
        Assert.Contains(">km/t<", WebUtility.HtmlDecode(await RenderFrame(DisplaySamples.Content(Now, language: DisplayLanguage.NorwegianBokmal))));
    }

    [Fact]
    public async Task Frame_LapTotalsSplitRowsOverColumnsInRankOrder()
    {
        var html = await RenderFrame(DisplaySamples.Content(Now), page: 2);
        Assert.Contains("vt-display-columns vt-display-columns-3", html);
        Assert.Equal(3, Count(html, "role=\"table\""));
        Assert.Equal(24 + 3, Count(html, "role=\"row\""));
        Assert.True(html.IndexOf(">8<", StringComparison.Ordinal) < html.IndexOf(">9<", StringComparison.Ordinal));
        Assert.Contains("vt-display-cell-laps vt-display-cell-measure", html);
        Assert.DoesNotContain("vt-display-cell-distance", html);
        Assert.Contains("vt-display-cell-distance", await RenderFrame(DisplaySamples.Content(Now), page: 1));
        // Fixed window: dates in the display zone, the exclusive end shown as the last day.
        Assert.Contains("24 Dec 2026 – 31 Dec 2026", WebUtility.HtmlDecode(html));
    }

    [Fact]
    public async Task Frame_TextPanelEscapesEverythingButBoldItalicAndLineBreaks()
    {
        var html = await RenderFrame(DisplaySamples.Content(Now), page: 1);
        Assert.Contains("<strong>Track closed</strong>", html);
        Assert.Contains("<em>Sunday</em>", html);
        Assert.Matches("Sunday</em>\\.<br ?/?>", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("class=\"vt-display-image vt-display-image-fit\"", html);
    }

    [Fact]
    public async Task Frame_PanelsCanHideTheirTitleBar()
    {
        var content = DisplaySamples.Content(Now);
        var shown = await RenderFrame(content, page: 1);
        Assert.Contains("vt-display-panel-head", shown);
        var hidden = content with
        {
            Pages = content.Pages.Select(page => page with
            {
                Panels = page.Panels.Select(panel => panel with { Settings = panel.Settings with { HideTitle = true } }).ToArray()
            }).ToArray()
        };
        var html = await RenderFrame(hidden, page: 1);
        Assert.DoesNotContain("vt-display-panel-head", html);
        Assert.DoesNotContain("vt-display-panel-title", html);
        Assert.DoesNotContain("vt-display-panel-period", html);
        Assert.Contains("vt-display-panel-body", html);
    }

    [Fact]
    public async Task Frame_LatestResultsShowIntermediateTimesUnderTheirDistance()
    {
        DisplayLatestResultRowDTO Row(string name, params (double? Distance, double Seconds)[] intermediates) =>
            new(Guid.NewGuid(), name, TimeSpan.FromSeconds(12), 16.7, 200, Now, [], false)
            {
                Intermediates = intermediates.Select(i => new DisplayIntermediateTimeDTO(i.Distance, TimeSpan.FromSeconds(i.Seconds))).ToArray()
            };
        DisplayContentDTO With(params DisplayLatestResultRowDTO[] rows) => DisplaySamples.Content(Now) with
        {
            Pages =
            [
                new(Guid.NewGuid(), 0, null, 10, DisplayPageLayout.Single,
                [
                    new(Guid.NewGuid(), 0, DisplayPanelKind.LatestResults, null,
                        new(Columns: [DisplayResultColumn.Time, DisplayResultColumn.Split]), DisplayPanelStatus.Ok, LatestResults: new(rows))
                ])
            ]
        };

        // Every row at the same distance: the header names it and the cells hold only the times.
        var shared = WebUtility.HtmlDecode(await RenderFrame(With(Row("Ada", (100, 6.1)), Row("Bea", (100, 6.4)))));
        Assert.Contains(">100 m<", shared);
        Assert.Contains(">6.100<", shared);
        Assert.Contains(">6.400<", shared);
        // Configured after the time, the intermediate times still come before it: they are passed first.
        Assert.True(shared.IndexOf("vt-display-cell-split", StringComparison.Ordinal) < shared.IndexOf("vt-display-cell-time", StringComparison.Ordinal));

        // Different distances: the generic header, each time with its distance; a row without one shows a dash.
        var mixed = WebUtility.HtmlDecode(await RenderFrame(With(Row("Ada", (100, 6.1), (150, 9)), Row("Bea", (100, 6.4)), Row("Cy"))));
        Assert.Contains(">Split<", mixed);
        Assert.Contains("100 m 6.100 · 150 m 9.000", mixed);
        Assert.Contains(">–<", mixed);

        // No row with intermediate times or splits: no split column at all.
        Assert.DoesNotContain("vt-display-cell-split", await RenderFrame(With(Row("Ada"))));
    }

    [Theory]
    [InlineData(DisplayLanguage.English)]
    [InlineData(DisplayLanguage.NorwegianBokmal)]
    public async Task Frame_MarksEveryDernyPacedTimeOnLatestResultsAndLeaderboards(DisplayLanguage language)
    {
        var content = DisplaySamples.Content(Now, language: language);
        var paced = content.Pages[0].Panels.Sum(panel => (panel.LatestResults?.Rows.Count(row => row.DernyPaced) ?? 0)
            + (panel.Leaderboard?.Rows.Count(row => row.DernyPaced) ?? 0));
        var html = await RenderFrame(content);

        Assert.True(paced > 1);
        // A mark of its own beside the name, so a long name cannot cut it off.
        Assert.Equal(paced, System.Text.RegularExpressions.Regex.Count(html,
            "<span class=\"vt-display-name-text\">[^<]*</span>(?:(?!vt-display-name-text).)*?<span class=\"vt-display-flag vt-display-flag-derny\" role=\"img\" aria-label=\"Derny\"[^>]*><svg",
            System.Text.RegularExpressions.RegexOptions.Singleline));
    }

    [Fact]
    public async Task Frame_LatestResultsShowEachRidersBestAndLapsToday()
    {
        DisplayLatestResultRowDTO Row(string name, double? best, long? laps) =>
            new(Guid.NewGuid(), name, TimeSpan.FromSeconds(12.5), 16, 200, Now, [], false)
            {
                RiderDayBest = best is { } seconds ? TimeSpan.FromSeconds(seconds) : null, RiderLapCount = laps
            };
        DisplayContentDTO With(DisplayLanguage language) => DisplaySamples.Content(Now, language: language) with
        {
            Pages =
            [
                new(Guid.NewGuid(), 0, null, 10, DisplayPageLayout.Single,
                [
                    new(Guid.NewGuid(), 0, DisplayPanelKind.LatestResults, null,
                        new(Columns: [DisplayResultColumn.Time, DisplayResultColumn.DayBest, DisplayResultColumn.LapsToday]), DisplayPanelStatus.Ok,
                        LatestResults: new([Row("Ada", 11.25, 1234), Row("Bea", null, null)]))
                ])
            ]
        };

        var html = WebUtility.HtmlDecode(await RenderFrame(With(DisplayLanguage.English)));
        Assert.Contains(">Best today<", html);
        Assert.Contains(">Laps today<", html);
        Assert.Contains(">11.250<", html);
        Assert.Contains(">1,234<", html);
        Assert.Contains("vt-display-cell-daybest\" role=\"cell\">–<", html);
        Assert.Contains("vt-display-cell-lapstoday\" role=\"cell\">–<", html);

        var norwegian = WebUtility.HtmlDecode(await RenderFrame(With(DisplayLanguage.NorwegianBokmal)));
        Assert.Contains(">Dagens beste<", norwegian);
        Assert.Contains(">Runder i dag<", norwegian);
    }

    [Fact]
    public async Task Frame_PanelsWithoutDataShowAMutedMessageNeverAnException()
    {
        var html = await RenderFrame(DisplaySamples.Content(Now), page: 3);
        Assert.Contains("Data is unavailable right now", html);
        Assert.Contains("Activity is shown for periods up to 31 days", html);
        Assert.Contains("This facility has no lap distance", html);
        Assert.Contains("<h2 class=\"vt-display-panel-title\">Longest distance</h2>", html);

        var content = DisplaySamples.Content(Now);
        var broken = content with
        {
            Pages =
            [
                new(Guid.NewGuid(), 0, null, 10, DisplayPageLayout.Grid2x2,
                [
                    new(Guid.NewGuid(), 0, DisplayPanelKind.Leaderboard, null, new(), DisplayPanelStatus.Ok),
                    new(Guid.NewGuid(), 1, (DisplayPanelKind)99, null, new(), (DisplayPanelStatus)42),
                    new(Guid.NewGuid(), 3, DisplayPanelKind.LatestResults, null, new(Columns: []), DisplayPanelStatus.Ok, LatestResults: new([]))
                ])
            ]
        };
        var rendered = await RenderFrame(broken);
        Assert.Equal(2, Count(rendered, "Data is unavailable right now"));
        Assert.Contains("No results yet", rendered);
        Assert.Contains("vt-display-panel-empty", rendered);
        Assert.Contains("Nothing to show yet", await RenderFrame(content with { Pages = [] }));
    }

    [Fact]
    public async Task Frame_FooterAndHeaderCanBeTurnedOff()
    {
        var content = DisplaySamples.Content(Now);
        var html = await RenderFrame(content with
        {
            Header = content.Header with { Enabled = false },
            Footer = content.Footer with { Enabled = false },
            TimeZone = "Not/AZone"
        });
        Assert.DoesNotContain("vt-display-header", html);
        Assert.DoesNotContain("vt-display-footer", html);
        Assert.Contains("vt-display-offline vt-display-offline-floating", html);
        // An unknown zone falls back to UTC instead of failing.
        Assert.Contains(">18:30:00<", (await RenderFrame(content with { TimeZone = "Not/AZone" }))
            .Replace("<time data-display-updated>", ">"));
    }

    [Theory]
    [InlineData(DisplayPeriodKind.Today, null, null, null, "Today")]
    [InlineData(DisplayPeriodKind.ThisWeek, null, null, null, "This week")]
    [InlineData(DisplayPeriodKind.ThisMonth, null, null, null, "This month")]
    [InlineData(DisplayPeriodKind.Season, 2026, 2027, null, "Season 2026–2027")]
    [InlineData(DisplayPeriodKind.Season, 2026, 2026, null, "Season 2026")]
    [InlineData(DisplayPeriodKind.PreviousSeason, 2025, 2026, null, "Previous season 2025–2026")]
    [InlineData(DisplayPeriodKind.AllTime, null, null, null, "All time")]
    [InlineData(DisplayPeriodKind.LastNDays, null, null, 7, "Last 7 days")]
    [InlineData(DisplayPeriodKind.LastNDays, null, null, 1, "Today")]
    public void Format_NamesPeriods(DisplayPeriodKind kind, int? startYear, int? endYear, int? days, string expected) =>
        Assert.Equal(expected, DisplayFormat.For(DisplayLanguage.English, "Europe/Oslo")
            .Period(new(kind, null, null, days, startYear, endYear)));

    [Fact]
    public void Format_ShowsTheWallClockOfCustomPeriodBoundsOffMidnight()
    {
        var en = DisplayFormat.For(DisplayLanguage.English, "Europe/Oslo");
        // 24 Dec 18:00 to 26 Dec 12:00 Oslo: times shown, the end as the exclusive end time.
        Assert.Equal("24 Dec 2026 18:00 – 26 Dec 2026 12:00", en.Period(new(DisplayPeriodKind.FixedWindow,
            new DateTimeOffset(2026, 12, 24, 17, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero))));
        // A midnight start with an end time: only the end shows a time.
        Assert.Equal("24 Dec 2026 – 31 Dec 2026 20:00", en.Period(new(DisplayPeriodKind.FixedWindow,
            new DateTimeOffset(2026, 12, 23, 23, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 31, 19, 0, 0, TimeSpan.Zero))));
    }

    [Fact]
    public void Format_ConvertsSiValuesForDisplay()
    {
        var en = DisplayFormat.For(DisplayLanguage.English, "Europe/Oslo");
        var nb = DisplayFormat.For(DisplayLanguage.NorwegianBokmal, "Europe/Oslo");
        Assert.Equal("54.0", en.Speed(15));
        Assert.Equal("54,0", nb.Speed(15));
        // Distances follow the WebUI rule: metres up to 10 km, km with one decimal, whole km over 100 km.
        Assert.Equal("8,400 m", en.Distance(8_400));
        Assert.Equal("10,000 m", en.Distance(10_000));
        Assert.Equal("12.3 km", en.Distance(12_345));
        Assert.Equal("12,3 km", nb.Distance(12_345));
        Assert.Equal("100.0 km", en.Distance(100_000));
        Assert.Equal("123 km", en.Distance(123_456));
        Assert.Equal(("1,235", "km"), en.DistanceParts(1_234_567));
        Assert.Equal("1:04.512", en.Duration(TimeSpan.FromMilliseconds(64_512)));
        Assert.Equal("Sesong 2026–2027", nb.Period(new(DisplayPeriodKind.Season, null, null, null, 2026, 2027)));
        // Summer time: 10:05 UTC is 12:05 in Oslo.
        Assert.Equal("12:05:09", en.ClockWithSeconds(new DateTimeOffset(2026, 7, 1, 10, 5, 9, TimeSpan.Zero)));
        Assert.Equal("Rider", en.Participant);
        Assert.Equal("Ryttere", nb.Participants);
        var skating = DisplayFormat.For(DisplayLanguage.NorwegianBokmal, "Europe/Oslo", "LongTrackSkating");
        Assert.Equal("Skøyteløper", skating.Participant);
        Assert.Equal("Skøyteløpere", skating.Participants);
        Assert.Equal("Rider", DisplayFormat.For(DisplayLanguage.English, null, "NotASport").Participant);
    }

    [Fact]
    public void Format_HasParticipantWordsForEverySportInBothLanguages()
    {
        foreach (var language in new[] { DisplayLanguage.English, DisplayLanguage.NorwegianBokmal })
            foreach (var sport in Enum.GetNames<VeloTime.Module.Facilities.Interface.Sports.SportType>())
            {
                var format = DisplayFormat.For(language, null, sport);
                Assert.DoesNotContain("SportParticipant", format.Participant);
                Assert.DoesNotContain("SportParticipant", format.Participants);
            }
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("**bold** and *italic*", "[strong:bold] and [em:italic]")]
    [InlineData("*italic with **bold** inside*", "[em:italic with [strong:bold] inside]")]
    [InlineData("**unclosed and *ok*", "**unclosed and [em:ok]")]
    [InlineData("5 * 3 = 15", "5 * 3 = 15")]
    [InlineData("****", "****")]
    [InlineData("<b>html</b>", "<b>html</b>")]
    public void RichText_ParsesOnlyBoldAndItalic(string text, string expected) =>
        Assert.Equal(expected, Flatten(Assert.Single(DisplayRichText.Parse(text))));

    [Fact]
    public void RichText_SplitsLinesOnAnyNewline() =>
        Assert.Equal(["a", "b", "c", ""], DisplayRichText.Parse("a\r\nb\rc\n").Select(Flatten));

    [Fact]
    public async Task Screen_RendersAStaticDocumentWithPageZeroAndNoCookies()
    {
        var (app, api) = await App();
        await using var _ = app;
        var client = app.GetTestClient();

        using var response = await client.GetAsync("/d/sample");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Contains("script-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<html lang=\"en\" class=\"vt-display-document vt-display-theme-light\">", html);
        Assert.Contains("data-pages=\"[12,12,12,8]\"", html);
        Assert.Contains("data-refresh-seconds=\"10\"", html);
        Assert.Contains("data-time-zone=\"Europe/Oslo\"", html);
        Assert.Contains("data-page=\"0\"", html);
        Assert.Contains("<script type=\"module\" src=\"/_content/VeloTime.Ui.Tokens/display.js\"></script>", html);
        Assert.Contains("/css/velotime.css", html);
        foreach (var shell in new[] { "blazor.web.js", "MudBlazor", "theme.js", "language.js", "vt-appbar", "cookie" })
            Assert.DoesNotContain(shell, html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=", html);
        // Anonymous: the screen's reads never carry a token or the visitor's cookies.
        Assert.All(api.Requests, request => Assert.Null(request.Headers.Authorization));

        using var dark = await client.GetAsync("/d/sample-dark");
        Assert.Contains("<html lang=\"nb-NO\" class=\"vt-display-document vt-display-theme-dark\">", await dark.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Screen_LinksFingerprintedAssetsThatAreCachedAsImmutable()
    {
        // Plain asset URLs are served as no-cache, so a kiosk revalidated every stylesheet on each page reload.
        var (app, _) = await App(staticAssets: true);
        await using var _app = app;
        var client = app.GetTestClient();
        using var manifest = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "VeloTime.WebUI.Mud.staticwebassets.endpoints.json")));
        var cacheControl = manifest.RootElement.GetProperty("Endpoints").EnumerateArray().ToLookup(
            endpoint => "/" + endpoint.GetProperty("Route").GetString(),
            endpoint => endpoint.GetProperty("ResponseHeaders").EnumerateArray()
                .Where(header => header.GetProperty("Name").GetString() == "Cache-Control")
                .Select(header => header.GetProperty("Value").GetString()).SingleOrDefault());

        foreach (var (path, count) in new[] { ("/d/sample", 4), ("/d/sample/b", 3), ("/d/nope", 3) })
        {
            using var response = await client.GetAsync(path);
            var html = await response.Content.ReadAsStringAsync();
            var assets = System.Text.RegularExpressions.Regex.Matches(html, "(?:href|src)=\"(/[^\"]+\\.(?:css|js))\"")
                .Select(match => match.Groups[1].Value).ToArray();
            Assert.Equal(count, assets.Length);
            Assert.Contains(assets, asset => asset.StartsWith("/css/velotime.", StringComparison.Ordinal));
            Assert.All(assets, asset => Assert.Contains("immutable", Assert.Single(cacheControl[asset].Distinct())));
        }
    }

    [Theory]
    [InlineData("/display/sample", "/d/sample")]
    [InlineData("/display/sample/basic", "/d/sample/b")]
    [InlineData("/display/sample/basic/0", "/d/sample/b")]
    [InlineData("/display/sample/basic/3", "/d/sample/b/3")]
    [InlineData("/display/rekorder/basic?x=1", "/d/rekorder/b?x=1")]
    [InlineData("/display/200/basic", "/d/200/b")]
    public async Task Screen_EarlierAddressesRedirectToTheShortOnes(string path, string target)
    {
        var (app, api) = await App();
        await using var _ = app;
        var client = app.GetTestClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(target, response.Headers.Location?.OriginalString);
        Assert.Equal("1", Assert.Single(response.Headers.GetValues(DisplayScreenEndpoints.MarkerHeader)));
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task Screen_UnknownSlugIsAPlainNotFoundPageAndAnOutageRetries()
    {
        var (app, api) = await App();
        await using var _ = app;
        var client = app.GetTestClient();

        using (var unknown = await client.GetAsync("/d/nope"))
        {
            var html = await unknown.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            Assert.Contains("Screen not found", html);
            Assert.Contains("http-equiv=\"refresh\"", html);
            Assert.False(unknown.Headers.Contains("Set-Cookie"));
        }
        var calls = api.Requests.Count;
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/d/Not_A_Slug"))
        {
            request.Headers.AcceptLanguage.ParseAdd("nb-NO");
            using var malformed = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
            Assert.Contains("Fant ikke skjermen", await malformed.Content.ReadAsStringAsync());
        }
        Assert.Equal(calls, api.Requests.Count);

        api.Override = _ => throw new HttpRequestException("down");
        using var outage = await client.GetAsync("/d/sample");
        var page = await outage.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, outage.StatusCode);
        Assert.Contains("Screen unavailable", page);
        Assert.Contains($"content=\"{DisplayScreenEndpoints.UnavailableRetrySeconds}\"", page);
        Assert.DoesNotContain("down", page);
    }

    [Theory]
    [InlineData("{\"slug\":")]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task MalformedUpstreamContentIsAnUnavailableDependencyNotAnErrorOrNotFound(string body)
    {
        var (app, api) = await App();
        await using var _ = app;
        var client = app.GetTestClient();
        api.Override = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            Headers = { ETag = new("\"broken\"") }
        };

        using (var screen = await client.GetAsync("/d/sample"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, screen.StatusCode);
            var html = await screen.Content.ReadAsStringAsync();
            Assert.Contains("Screen unavailable", html);
            Assert.Contains($"content=\"{DisplayScreenEndpoints.UnavailableRetrySeconds}\"", html);
        }
        foreach (var path in new[] { "/bff/displays/sample/frame?page=0", "/bff/displays/sample/content" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
            Assert.Contains(DisplayErrorCodes.DependencyUnavailable, await response.Content.ReadAsStringAsync());
            Assert.False(response.Headers.Contains("ETag"));
        }
    }

    [Fact]
    public async Task ScreenAnswersCarryTheVeloTimeMarkerAndFrameNotFoundNamesItsCode()
    {
        var (app, api) = await App();
        await using var _ = app;
        var client = app.GetTestClient();

        using (var screen = await client.GetAsync("/d/sample"))
            Assert.Equal("1", screen.Headers.GetValues(DisplayScreenEndpoints.MarkerHeader).Single());
        using (var missing = await client.GetAsync("/d/nope"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal("1", missing.Headers.GetValues(DisplayScreenEndpoints.MarkerHeader).Single());
        }
        using (var frame = await client.GetAsync("/bff/displays/nope/frame?page=0"))
        {
            Assert.Equal(HttpStatusCode.NotFound, frame.StatusCode);
            Assert.Equal("application/problem+json", frame.Content.Headers.ContentType!.MediaType);
            Assert.Contains($"\"code\":\"{DisplayErrorCodes.NotFound}\"", await frame.Content.ReadAsStringAsync());
        }
        api.Override = _ => throw new HttpRequestException("down");
        // A screen this WebUI never rendered (no last good content to stand in) gets the unavailable page.
        using var outage = await client.GetAsync("/d/sample-dark");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, outage.StatusCode);
        Assert.Equal("1", outage.Headers.GetValues(DisplayScreenEndpoints.MarkerHeader).Single());
        // One it rendered keeps showing that content, still marked as VeloTime's.
        using var stale = await client.GetAsync("/d/sample");
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        Assert.Equal("1", stale.Headers.GetValues(DisplayScreenEndpoints.MarkerHeader).Single());
    }

    [Fact]
    public async Task InactiveScreen_IsAPaymentRequiredPageThatChecksBackAndItsFrameAsksForAReload()
    {
        var inactive = DisplaySamples.Content(Now) with { Pages = [], IsInactive = true, RefreshSeconds = 10 };
        var (app, _) = await App(new DisplaySamples.FakeDisplaysApi(slug => slug == "sample" ? inactive : null));
        await using var _app = app;
        var client = app.GetTestClient();

        using (var screen = await client.GetAsync("/d/sample"))
        {
            var html = await screen.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.PaymentRequired, screen.StatusCode);
            Assert.Equal("1", screen.Headers.GetValues(DisplayScreenEndpoints.MarkerHeader).Single());
            Assert.Contains($"http-equiv=\"refresh\" content=\"{DisplayScreenEndpoints.InactiveRetrySeconds}\"", html);
            Assert.DoesNotContain("display.js", html);
            Assert.DoesNotContain("Screen not found", html);
        }
        using var frame = await client.GetAsync("/bff/displays/sample/frame?page=0");
        Assert.Equal(HttpStatusCode.PaymentRequired, frame.StatusCode);
        Assert.Equal("application/problem+json", frame.Content.Headers.ContentType!.MediaType);
        Assert.Contains($"\"code\":\"{DisplayErrorCodes.FacilityInactive}\"", await frame.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AnonymousReaderDoesNotRetryAFailedUpstreamRead()
    {
        var api = new DisplaySamples.FakeDisplaysApi(_ => null)
        {
            Override = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        };
        var builder = WebApplication.CreateBuilder();
        // As ServiceDefaults does for every client.
        builder.Services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        builder.AddWebUiDisplays();
        builder.Services.AddHttpClient(DisplayContentReader.ClientName).ConfigurePrimaryHttpMessageHandler(() => api);
        await using var provider = builder.Services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<DisplayContentReader>();

        await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadContentAsync("sample", null, CancellationToken.None));
        Assert.Single(api.Requests);
    }

    [Fact]
    public async Task Content_PassesTheUpstreamJsonAndETagThroughAndAnswersNotModified()
    {
        var (app, api) = await App();
        await using var _ = app;
        var client = app.GetTestClient();

        using var first = await client.GetAsync("/bff/displays/sample/content");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("application/json", first.Content.Headers.ContentType!.MediaType);
        Assert.True(first.Headers.CacheControl!.NoCache);
        var etag = first.Headers.ETag!.ToString();
        var body = await first.Content.ReadAsStringAsync();
        Assert.Contains("\"slug\":\"sample\"", body);
        Assert.Contains("\"theme\":\"light\"", body);

        using var again = new HttpRequestMessage(HttpMethod.Get, "/bff/displays/sample/content");
        again.Headers.TryAddWithoutValidation("If-None-Match", etag);
        using var notModified = await client.SendAsync(again);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Equal(etag, notModified.Headers.ETag!.ToString());
        Assert.Equal(etag, api.Requests.Last().Headers.GetValues("If-None-Match").Single());

        using var missing = await client.GetAsync("/bff/displays/nope/content");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        api.Override = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        using var failed = await client.GetAsync("/bff/displays/sample/content");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
    }

    [Fact]
    public async Task Frame_IsAnHtmlFragmentPerPageWithItsOwnETag()
    {
        var version = 3L;
        var api = new DisplaySamples.FakeDisplaysApi(slug => slug == "sample" ? DisplaySamples.Content(Now, version: version) : null);
        var (app, _) = await App(api);
        await using var __ = app;
        var client = app.GetTestClient();

        using var page0 = await client.GetAsync("/bff/displays/sample/frame?page=0");
        Assert.Equal(HttpStatusCode.OK, page0.StatusCode);
        Assert.Equal("text/html", page0.Content.Headers.ContentType!.MediaType);
        Assert.Equal("3", page0.Headers.GetValues(DisplayScreenEndpoints.VersionHeader).Single());
        var html = await page0.Content.ReadAsStringAsync();
        Assert.StartsWith("<div class=\"vt-display ", html.TrimStart());
        Assert.DoesNotContain("<html", html);
        var tag0 = page0.Headers.ETag!.ToString();

        // The screen document embeds the same tag, so its first poll answers 304.
        var screen = await client.GetStringAsync("/d/sample");
        Assert.Contains($"data-frame-etag=\"{WebUtility.HtmlEncode(tag0)}\"", screen);

        using (var same = await Get(client, "/bff/displays/sample/frame?page=0", tag0))
        {
            Assert.Equal(HttpStatusCode.NotModified, same.StatusCode);
            Assert.Equal(tag0, same.Headers.ETag!.ToString());
        }
        // Another page with page 0's tag renders, under a different tag.
        using (var page1 = await Get(client, "/bff/displays/sample/frame?page=1", tag0))
        {
            Assert.Equal(HttpStatusCode.OK, page1.StatusCode);
            Assert.NotEqual(tag0, page1.Headers.ETag!.ToString());
            Assert.Contains("data-page=\"1\"", await page1.Content.ReadAsStringAsync());
        }
        Assert.False(api.Requests.Last().Headers.Contains("If-None-Match"));

        // A save changes the content tag and reports the new version.
        version = 4;
        using (var saved = await Get(client, "/bff/displays/sample/frame?page=0", tag0))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.Equal("4", saved.Headers.GetValues(DisplayScreenEndpoints.VersionHeader).Single());
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/bff/displays/nope/frame?page=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/bff/displays/sample/frame?page=-1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/bff/displays/sample/frame?page=20")).StatusCode);
    }

    [Theory]
    [InlineData("\"abc\"", 0, null)]
    [InlineData("\"abc.1.x\"", 1, null)]
    [InlineData("garbage", 0, null)]
    public void FrameETag_OnlyUnwrapsItsOwnTags(string ifNoneMatch, int page, string? expected) =>
        Assert.Equal(expected, DisplayScreenEndpoints.ContentTagFor(ifNoneMatch, page));

    [Fact]
    public void FrameETag_RoundTripsTheContentTagForTheSamePage()
    {
        var tag = DisplayScreenEndpoints.FrameETag("\"0123abcd\"", 2)!;
        Assert.Equal("\"0123abcd\"", DisplayScreenEndpoints.ContentTagFor("W/" + tag, 2));
        Assert.Equal("\"0123abcd\"", DisplayScreenEndpoints.ContentTagFor("\"other\", " + tag, 2));
        Assert.Null(DisplayScreenEndpoints.ContentTagFor(tag, 1));
        Assert.Null(DisplayScreenEndpoints.FrameETag(null, 0));
    }

    [Fact]
    public async Task Asset_ProxiesBytesWithImmutableCachingAndSafeHeaders()
    {
        var (app, _) = await App();
        await using var __ = app;
        var client = app.GetTestClient();

        using var asset = await client.GetAsync($"/bff/displays/assets/{DisplaySamples.LeftLogo}");
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal(DisplayContentTypes.Svg, asset.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", asset.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(DisplayScreenEndpoints.AssetSecurityPolicy, asset.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(asset.Headers.CacheControl!.Public);
        Assert.Equal(TimeSpan.FromDays(365), asset.Headers.CacheControl.MaxAge);
        Assert.Contains("immutable", asset.Headers.CacheControl.ToString());
        Assert.Equal(DisplaySamples.Svg(DisplaySamples.LeftLogo), await asset.Content.ReadAsStringAsync());
        Assert.False(asset.Headers.Contains("Set-Cookie"));
        var etag = asset.Headers.ETag!.ToString();

        using (var cached = await Get(client, $"/bff/displays/assets/{DisplaySamples.LeftLogo}", etag))
        {
            Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
            Assert.Equal(etag, cached.Headers.ETag!.ToString());
        }
        using var missing = await client.GetAsync($"/bff/displays/assets/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("nosniff", missing.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(DisplayScreenEndpoints.AssetSecurityPolicy, missing.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/bff/displays/assets/not-a-guid")).StatusCode);
    }

    [Fact]
    public async Task BasicScreen_IsAScriptFreeDocumentThatRefreshesToTheNextPage()
    {
        var (app, api) = await App();
        await using var _ = app;
        var client = app.GetTestClient();

        using var response = await client.GetAsync("/d/sample/b");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Equal(DisplayScreenEndpoints.ScreenSecurityPolicy, response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(response.Headers.CacheControl!.NoCache);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("1", response.Headers.GetValues(DisplayScreenEndpoints.MarkerHeader).Single());
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("display.js", html);
        Assert.DoesNotContain("data-frame-etag", html);
        Assert.DoesNotContain("style=", html);
        Assert.Contains("class=\"vt-display-screen vt-display-screen-basic\"", html);
        // Four pages of 12, 12, 12 and 8 seconds: each page shows for its own duration, then the next.
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"12;url=/d/sample/b/1\" />", html);
        Assert.Contains("data-page=\"0\"", html);
        // The clock is the render time (18:35 UTC is 19:35 in Oslo), not the content's composition time.
        Assert.Contains("<time class=\"vt-display-clock\" data-display-clock>19:35</time>", html);
        // "Updated" is the composition time, with seconds (the fake API composes at request time).
        Assert.Matches("Updated <time data-display-updated>\\d{2}:\\d{2}:\\d{2}</time>", html);
        Assert.All(api.Requests, request => Assert.Null(request.Headers.Authorization));

        var third = await client.GetStringAsync("/d/sample/b/2");
        Assert.Contains("data-page=\"2\"", third);
        Assert.Contains("content=\"12;url=/d/sample/b/3\"", third);
        var last = await client.GetStringAsync("/d/sample/b/3");
        Assert.Contains("data-page=\"3\"", last);
        Assert.Contains("content=\"8;url=/d/sample/b\"", last);
        // Pages wrap around the page count, as frames do.
        var wrapped = await client.GetStringAsync("/d/sample/b/5");
        Assert.Contains("data-page=\"1\"", wrapped);
        Assert.Contains("content=\"12;url=/d/sample/b/2\"", wrapped);
        Assert.Contains("<h1 class=\"vt-display-title\">This season</h1>", wrapped);

        // The page range is the frame route's: 400 outside 0-19, and a non-number is not a basic-screen route.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/d/sample/b/-1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/d/sample/b/20")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/d/sample/b/x")).StatusCode);

        // The script screen is unchanged.
        Assert.Contains("<script type=\"module\" src=\"/_content/VeloTime.Ui.Tokens/display.js\"></script>", await client.GetStringAsync("/d/sample"));
    }

    [Fact]
    public async Task BasicScreen_WithOnePageOrNoneReloadsItselfAfterTheRefreshInterval()
    {
        var content = DisplaySamples.Content(Now);
        var api = new DisplaySamples.FakeDisplaysApi(slug => slug switch
        {
            "single" => content with { Slug = "single", RefreshSeconds = 25, Pages = [content.Pages![0]] },
            "empty" => content with { Slug = "empty", RefreshSeconds = 15, Pages = [] },
            _ => null
        });
        var (app, _) = await App(api);
        await using var __ = app;
        var client = app.GetTestClient();

        var single = await client.GetStringAsync("/d/single/b");
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"25;url=/d/single/b\" />", single);
        Assert.Contains("content=\"25;url=/d/single/b\"", await client.GetStringAsync("/d/single/b/7"));
        var empty = await client.GetStringAsync("/d/empty/b");
        Assert.Contains("content=\"15;url=/d/empty/b\"", empty);
        Assert.Contains("Nothing to show yet", empty);
    }

    [Fact]
    public async Task BasicScreen_NotFoundAndOutagePagesRefreshBackToTheBasicScreen()
    {
        var (app, api) = await App();
        await using var _ = app;
        var client = app.GetTestClient();

        using (var unknown = await client.GetAsync("/d/nope/b/2"))
        {
            var html = await unknown.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            Assert.Contains("Screen not found", html);
            Assert.Contains($"content=\"{DisplayScreenEndpoints.NotFoundRetrySeconds};url=/d/nope/b\"", html);
            Assert.DoesNotContain("<script", html);
            Assert.False(unknown.Headers.Contains("Set-Cookie"));
            Assert.Equal("1", unknown.Headers.GetValues(DisplayScreenEndpoints.MarkerHeader).Single());
            Assert.Equal(DisplayScreenEndpoints.ScreenSecurityPolicy, unknown.Headers.GetValues("Content-Security-Policy").Single());
        }
        // The slug from the URL is encoded in the refresh target.
        using (var malformed = await client.GetAsync("/d/a%22b%3Cc/b"))
            Assert.Contains("url=/d/a%22b%3Cc/b\"", await malformed.Content.ReadAsStringAsync());
        // The script screen's 404 keeps reloading itself.
        Assert.Contains($"content=\"{DisplayScreenEndpoints.NotFoundRetrySeconds}\"", await (await client.GetAsync("/d/nope")).Content.ReadAsStringAsync());

        api.Override = _ => throw new HttpRequestException("down");
        using var outage = await client.GetAsync("/d/sample/b/1");
        var page = await outage.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, outage.StatusCode);
        Assert.Contains("Screen unavailable", page);
        Assert.Contains($"content=\"{DisplayScreenEndpoints.UnavailableRetrySeconds};url=/d/sample/b\"", page);
        Assert.Equal("1", outage.Headers.GetValues(DisplayScreenEndpoints.MarkerHeader).Single());
    }

    [Fact]
    public async Task BasicScreen_DisplaysTimingOutRendersTheLastGoodContentInsteadOfAnUnavailablePage()
    {
        var (app, api) = await App();
        await using var _ = app;
        var client = app.GetTestClient();

        var fresh = await client.GetStringAsync("/d/sample/b/1");
        Assert.Contains("<h1 class=\"vt-display-title\">This season</h1>", fresh);

        // The Displays read times out (the reader's resilience timeout) or fails outright: the basic screen keeps
        // turning its pages with the last content it rendered, and tries Displays again on every page.
        // Any other failure falls back the same way: a public screen always shows its last good view.
        foreach (var failure in new Func<Exception>[]
                 {
                     () => new Polly.Timeout.TimeoutRejectedException(), () => new HttpRequestException("down"),
                     () => new InvalidOperationException("unexpected")
                 })
        {
            api.Override = _ => throw failure();
            var calls = api.Requests.Count;
            using var stale = await client.GetAsync("/d/sample/b/1");
            var html = await stale.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
            Assert.Contains("<h1 class=\"vt-display-title\">This season</h1>", html);
            Assert.Contains("content=\"12;url=/d/sample/b/2\"", html);
            Assert.DoesNotContain("Screen unavailable", html);
            Assert.Equal(calls + 1, api.Requests.Count);
            // Every page of the stored content is served, and the script screen document falls back too.
            Assert.Contains("data-page=\"2\"", await client.GetStringAsync("/d/sample/b/2"));
            Assert.Contains("data-slug=\"sample\"", await client.GetStringAsync("/d/sample"));
        }

        // A screen that never loaded has nothing to stand in: the self-refreshing unavailable page, never a crash.
        using (var never = await client.GetAsync("/d/sample-dark/b"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, never.StatusCode);
            Assert.Contains("Screen unavailable", await never.Content.ReadAsStringAsync());
        }

        // Displays answering again: fresh content; a slug Displays no longer knows (deleted or disabled) is forgotten.
        api.Override = null;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/d/sample/b")).StatusCode);
        api.Override = request => request.RequestUri!.AbsolutePath.Contains("/content", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : null;
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/d/sample/b")).StatusCode);
        api.Override = _ => throw new HttpRequestException("down");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/d/sample/b")).StatusCode);
    }

    [Fact]
    public void LastGoodContent_ExpiresAfterItsLifetime()
    {
        var clock = new MovableTime(Now);
        var lastGood = new DisplayLastGoodContent(clock);
        lastGood.Store(DisplaySamples.Content(Now));
        clock.Now = Now + DisplayLastGoodContent.Lifetime;
        Assert.NotNull(lastGood.Get("sample"));
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.Null(lastGood.Get("sample"));
    }

    private sealed class MovableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void ScreenCss_EveryContainerUnitHasAViewportFallbackAndPortraitStacksWithoutContainerQueries()
    {
        var css = File.ReadAllText(Path.Combine(FindRepository(), "src", "Ui.Tokens", "wwwroot", "velotime-display.css"));
        var start = css.IndexOf(".vt-display {", StringComparison.Ordinal);
        Assert.True(start > 0);
        var block = System.Text.RegularExpressions.Regex.Replace(css[start..], @"/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        // Ranges of the @supports (width: 1cqmin) blocks, where container units need no fallback.
        var supported = new List<(int Start, int End)>();
        for (var at = block.IndexOf("@supports (width: 1cqmin)", StringComparison.Ordinal); at >= 0;
             at = block.IndexOf("@supports (width: 1cqmin)", at + 1, StringComparison.Ordinal))
        {
            var depth = 0;
            var end = block.IndexOf('{', at);
            for (; end < block.Length; end++)
                if (block[end] == '{') depth++;
                else if (block[end] == '}' && --depth == 0) break;
            supported.Add((at, end));
        }
        Assert.NotEmpty(supported);
        var cq = new System.Text.RegularExpressions.Regex(@"\b(\d*\.?\d+)(cqmin|cqmax|cqw|cqh|cqi|cqb)\b");
        var checkedDeclarations = 0;
        var offset = 0;
        foreach (var declaration in block.Split(';', '{', '}'))
        {
            var at = block.IndexOf(declaration, offset, StringComparison.Ordinal);
            offset = at + declaration.Length;
            var trimmed = declaration.Trim();
            if (!cq.IsMatch(declaration) || trimmed.StartsWith('@')) continue;
            if (supported.Any(range => at > range.Start && at < range.End)) continue;
            // A custom property or a declaration with var() is checked only when computed, so it cannot fall back to an
            // earlier declaration: those take container units under @supports only.
            Assert.False(trimmed.StartsWith("--", StringComparison.Ordinal) || trimmed.Contains("var(", StringComparison.Ordinal),
                $"Container units with no possible fallback outside @supports: {trimmed}");
            var fallback = cq.Replace(trimmed, m => m.Groups[1].Value + m.Groups[2].Value switch
            {
                "cqmin" => "vmin", "cqmax" => "vmax", "cqw" or "cqi" => "vw", _ => "vh"
            });
            var preceding = block[..at].TrimEnd();
            Assert.True(preceding.EndsWith(fallback + ";", StringComparison.Ordinal) || preceding.EndsWith(fallback, StringComparison.Ordinal),
                $"No viewport fallback before: {trimmed}");
            checkedDeclarations++;
        }
        Assert.True(checkedDeclarations > 30, $"Only {checkedDeclarations} container-unit declarations found.");
        Assert.Contains("@media (max-aspect-ratio: 999/1000)", block);
        Assert.Contains(".vt-display-screen .vt-display-layout-twocolumns .vt-display-body", block);
        // Chrome 56 (Tizen 4 screens) gives the body's fr rows the panel's height only from a zero flex basis; with an auto
        // basis the panel shrinks to its content and the challenge ranking gets no height at all.
        Assert.Contains(".vt-display-body { flex: 1 1 0;", block);
        // Theme colours avoid color-mix, which older engines drop (custom properties cannot fall back).
        var themes = css[css.IndexOf(".vt-display-theme-light {", StringComparison.Ordinal)..start];
        Assert.DoesNotContain("color-mix", themes[..themes.IndexOf("html.vt-display-document", StringComparison.Ordinal)]);
    }

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln"))) return directory.FullName;
        throw new InvalidOperationException("Could not locate the repository.");
    }

    /// <summary>The basic screen's render time.</summary>
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static async Task<HttpResponseMessage> Get(HttpClient client, string path, string ifNoneMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await client.SendAsync(request);
    }

    private static string Flatten(IReadOnlyList<DisplayRichText.Node> nodes) => string.Concat(nodes.Select(node =>
        node.Tag is null ? node.Text : $"[{node.Tag}:{Flatten(node.Children ?? [])}]"));

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static async Task<string> RenderFrame(DisplayContentDTO content, int page = 0)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<DisplayFrame>(ParameterView.FromDictionary(
            new Dictionary<string, object?> { [nameof(DisplayFrame.Content)] = content, [nameof(DisplayFrame.PageIndex)] = page }))).ToHtmlString());
    }

    /// <summary>The screen routes in a pipeline like production's: cookie auth, antiforgery and localization.</summary>
    internal static async Task<(WebApplication App, DisplaySamples.FakeDisplaysApi Api)> App(DisplaySamples.FakeDisplaysApi? api = null,
        bool staticAssets = false, bool outputCache = false, bool access = false,
        Action<IServiceCollection>? configure = null)
    {
        api ??= new DisplaySamples.FakeDisplaysApi(slug => slug switch
        {
            "sample" => DisplaySamples.Content(Now),
            "sample-dark" => DisplaySamples.Content(Now, DisplayTheme.Dark, DisplayLanguage.NorwegianBokmal, slug: "sample-dark"),
            _ => null
        });
        // With staticAssets: the WebUI's own build manifest and Razor component endpoints, as Program.cs maps them.
        var builder = staticAssets
            ? WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(VeloTime.WebUI.Mud.Components.App).Assembly.GetName().Name,
                ContentRootPath = AppContext.BaseDirectory,
                EnvironmentName = Environments.Production
            })
            : WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        if (staticAssets) builder.Services.AddRazorComponents();
        builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
        builder.Services.AddHttpClient(DisplayContentReader.ClientName, client => client.BaseAddress = new("http://displays.invalid"))
            .ConfigurePrimaryHttpMessageHandler(() => api);
        builder.Services.AddScoped<DisplayContentReader>();
        builder.Services.AddSingleton<TimeProvider>(new FixedTime(Now.AddMinutes(5)));
        builder.Services.AddSingleton<DisplayLastGoodContent>();
        builder.Services.AddSingleton<DisplayAccessRules>();
        // configure replaces the in-memory output cache (e.g. with the Valkey store).
        if (configure is not null) configure(builder.Services);
        else if (outputCache) builder.Services.AddOutputCache(VeloTime.WebUI.Mud.Caching.PublicOutputCache.AddPolicies);
        var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.UseAntiforgery();
        if (access) app.UseDisplayAccess();
        if (outputCache) app.UseOutputCache();
        if (staticAssets)
        {
            app.MapStaticAssets();
            app.MapRazorComponents<VeloTime.WebUI.Mud.Components.App>();
        }
        app.MapDisplayScreenEndpoints();
        await app.StartAsync();
        return (app, api);
    }
}

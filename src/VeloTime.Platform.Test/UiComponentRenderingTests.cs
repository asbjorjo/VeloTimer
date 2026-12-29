using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components.Ui;

namespace VeloTime.Platform.Test;

/// <summary>Markup contracts of the shared redesign components that pages and stylesheets rely on.</summary>
public sealed class UiComponentRenderingTests
{
    [Fact]
    public async Task PageHeader_RendersOneHeadingWithSubtitleAndActions()
    {
        var html = await Render<PageHeader>(new()
        {
            [nameof(PageHeader.Title)] = "Installations",
            [nameof(PageHeader.Subtitle)] = "Timing hardware",
            [nameof(PageHeader.Actions)] = (RenderFragment)(b => b.AddMarkupContent(0, "<button>New</button>"))
        });
        Assert.Equal(1, Count(html, "<h1"));
        Assert.Contains("vt-page-title", html);
        Assert.Contains("Timing hardware", html);
        Assert.Contains("<div class=\"vt-page-actions\"><button>New</button></div>", html);
    }

    [Theory]
    [InlineData(StatusTone.Success, "vt-tone-success")]
    [InlineData(StatusTone.Live, "vt-tone-live")]
    [InlineData(StatusTone.Neutral, "vt-tone-neutral")]
    public async Task StatusChip_CarriesToneClassAndState(StatusTone tone, string expected)
    {
        var html = await Render<StatusChip>(new()
        {
            [nameof(StatusChip.Tone)] = tone,
            [nameof(StatusChip.Text)] = "Online",
            [nameof(StatusChip.State)] = "online"
        });
        Assert.Contains(expected, html);
        Assert.Contains("data-state=\"online\"", html);
        Assert.Contains("vt-status-dot", html);
        Assert.Contains(">Online<", html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PageSection_WithBoundExpandedCollapsesToItsHeader(bool expanded)
    {
        var html = await Render<PageSection>(new()
        {
            [nameof(PageSection.Title)] = "Conditions",
            [nameof(PageSection.Subtitle)] = "The air",
            [nameof(PageSection.Actions)] = (RenderFragment)(b => b.AddMarkupContent(0, "<button>Upload</button>")),
            [nameof(PageSection.ChildContent)] = (RenderFragment)(b => b.AddMarkupContent(0, "<p>Body</p>")),
            [nameof(PageSection.Expanded)] = expanded,
            [nameof(PageSection.ExpandedChanged)] = EventCallback.Factory.Create<bool>(this, _ => { })
        });
        Assert.Contains($"aria-expanded=\"{(expanded ? "true" : "false")}\"", html);
        Assert.Contains("<span>Conditions</span>", html);
        Assert.Contains("<button>Upload</button>", html);
        Assert.Equal(expanded, html.Contains("<p>Body</p>"));
        Assert.Equal(expanded, html.Contains("The air"));
        Assert.Equal(!expanded, html.Contains("vt-section collapsed"));
    }

    [Fact]
    public async Task PageSection_WithoutBoundExpandedHasNoToggle()
    {
        var html = await Render<PageSection>(new()
        {
            [nameof(PageSection.Title)] = "Sets",
            [nameof(PageSection.ChildContent)] = (RenderFragment)(b => b.AddMarkupContent(0, "<p>Body</p>"))
        });
        Assert.DoesNotContain("aria-expanded", html);
        Assert.Contains("<p>Body</p>", html);
    }

    [Fact]
    public async Task StatTile_ShowsValueUnitCaptionAndSparkline()
    {
        var html = await Render<StatTile>(new()
        {
            [nameof(StatTile.Label)] = "Best lap",
            [nameof(StatTile.Value)] = "17.204",
            [nameof(StatTile.Unit)] = "s",
            [nameof(StatTile.Caption)] = "HttpRequestException: down",
            [nameof(StatTile.Tone)] = StatusTone.Error,
            [nameof(StatTile.Trend)] = new double?[] { 1, null, 3 },
            [nameof(StatTile.TrendLabel)] = "Trend",
            [nameof(StatTile.TestId)] = "tile"
        });
        Assert.Contains("vt-tone-error", html);
        Assert.Contains("data-testid=\"tile\"", html);
        Assert.Contains("17.204<span class=\"vt-stat-unit\">s</span>", html);
        Assert.Contains("HttpRequestException: down", html);
        Assert.Contains("points=\"0,26 120,0\"", html);
        Assert.Contains("aria-label=\"Trend\"", html);
    }

    [Fact]
    public async Task StatTile_LoadingShowsSkeletonInsteadOfValue()
    {
        var html = await Render<StatTile>(new() { [nameof(StatTile.Label)] = "Laps", [nameof(StatTile.Value)] = "12", [nameof(StatTile.Loading)] = true });
        Assert.Contains("mud-skeleton", html);
        Assert.DoesNotContain("vt-stat-value", html);
    }

    [Fact]
    public async Task ResultsTable_MarksPodiumHighlightAndBadges()
    {
        IReadOnlyList<ResultsTableRow> rows =
        [
            new("Ada", "17.204", "52.3", "Arena", null, 1, ResultBadge.Record, false, "/riders/ada"),
            new("Bo", "17.900", "50.3", "Arena", null, 2, ResultBadge.None, true, null),
            new("Cy", "18.000", "50.0", "Arena", null, 3, ResultBadge.PersonalBest, false, null),
            new("Di", "18.100", "49.7", "Arena", null, 4, ResultBadge.None, false, null)
        ];
        var html = await Render<ResultsTable>(new()
        {
            [nameof(ResultsTable.Rows)] = rows,
            [nameof(ResultsTable.RiderHeader)] = "Rider",
            [nameof(ResultsTable.PrimaryHeader)] = "Time",
            [nameof(ResultsTable.SecondaryHeader)] = "Speed",
            [nameof(ResultsTable.FacilityHeader)] = "Facility",
            [nameof(ResultsTable.FixedRows)] = 6
        });
        Assert.Contains("class=\"result-row podium-1\"", html);
        Assert.Contains("class=\"result-row podium-2 highlight\"", html);
        Assert.Contains("class=\"result-row podium-3\"", html);
        Assert.Contains("class=\"result-row\"", html);
        Assert.Contains("<a href=\"/riders/ada\">Ada</a>", html);
        Assert.Contains("vt-badge-record\">Record<", html);
        Assert.Contains("vt-badge-pb\">PB<", html);
        Assert.Equal(2, Count(html, "class=\"placeholder-row\""));
        Assert.Equal(5, Count(html, "scope=\"col\""));
    }

    /// <summary>
    /// On a phone a long name hid the badge after it, so only riders with short names looked derny-paced: the name
    /// truncates on its own and the badges stay outside it.
    /// </summary>
    [Fact]
    public async Task ResultsTable_KeepsBadgesOutsideTheTruncatedName()
    {
        IReadOnlyList<ResultsTableRow> rows =
        [
            new("Bo", "22.187", DernyPaced: true),
            new("Wilhelmina Featherstonehaugh", "22.151", DernyPaced: true, Exclusion: LeaderboardExclusionKind.Derny)
        ];
        var html = await Render<ResultsTable>(new()
        {
            [nameof(ResultsTable.Rows)] = rows,
            [nameof(ResultsTable.RiderHeader)] = "Rider",
            [nameof(ResultsTable.PrimaryHeader)] = "Time"
        });
        Assert.Matches("""<span class="vt-result-name">\s*Bo\s*</span>\s*<span class="vt-badge vt-badge-derny""", html);
        Assert.Matches("""<span class="vt-result-name">\s*Wilhelmina Featherstonehaugh\s*</span>\s*<span class="vt-badge vt-badge-derny""", html);
        // A symbol named for screen readers, once per row also when the time is in a derny period.
        Assert.Equal(2, Count(html, "role=\"img\" aria-label=\"Derny\""));
    }

    [Fact]
    public async Task ResultsTable_EmptyShowsStatusRowAndKeepsFootprint()
    {
        var html = await Render<ResultsTable>(new()
        {
            [nameof(ResultsTable.RiderHeader)] = "Rider",
            [nameof(ResultsTable.PrimaryHeader)] = "Time",
            [nameof(ResultsTable.ShowRank)] = false,
            [nameof(ResultsTable.EmptyText)] = "Nothing yet",
            [nameof(ResultsTable.FixedRows)] = 3
        });
        Assert.Contains("<td colspan=\"2\" role=\"status\">Nothing yet</td>", html);
        Assert.Equal(2, Count(html, "class=\"placeholder-row\""));
        Assert.DoesNotContain("class=\"rank\"", html);
    }

    [Fact]
    public async Task EmptyAndErrorStates_RenderStatusAndRetry()
    {
        var empty = await Render<EmptyState>(new() { [nameof(EmptyState.Title)] = "No records", [nameof(EmptyState.Message)] = "Add one" });
        Assert.Contains("role=\"status\"", empty);
        Assert.Contains("No records", empty);
        Assert.Contains("Add one", empty);

        var error = await Render<ErrorState>(new()
        {
            [nameof(ErrorState.Message)] = "Could not load",
            [nameof(ErrorState.OnRetry)] = EventCallback.Factory.Create(this, () => { })
        });
        Assert.Contains("role=\"alert\"", error);
        Assert.Contains("Could not load", error);
        Assert.Contains(">Retry<", error);

        var noRetry = await Render<ErrorState>(new() { [nameof(ErrorState.Message)] = "Could not load" });
        Assert.DoesNotContain(">Retry<", noRetry);
    }

    [Theory]
    [InlineData(true, false, "mud-skeleton")]
    [InlineData(true, true, "vt-refresh-bar")]
    [InlineData(false, true, "content")]
    public async Task LoadState_SkeletonFirstThenRefreshBar(bool loading, bool hasContent, string expected)
    {
        var html = await Render<LoadState>(new()
        {
            [nameof(LoadState.Loading)] = loading,
            [nameof(LoadState.HasContent)] = hasContent,
            [nameof(LoadState.ChildContent)] = (RenderFragment)(b => b.AddMarkupContent(0, "<p>content</p>"))
        });
        Assert.Contains(expected, html);
        Assert.Contains($"aria-busy=\"{(loading ? "true" : "false")}\"", html);
        Assert.Equal(hasContent, html.Contains("<p>content</p>"));
    }

    [Fact]
    public async Task FilterBar_ShowsActiveChipsAndClearAll()
    {
        var html = await Render<FilterBar>(new()
        {
            [nameof(FilterBar.ChildContent)] = (RenderFragment)(b => b.AddMarkupContent(0, "<input id=\"search\" />")),
            [nameof(FilterBar.Active)] = new List<ActiveFilter> { new("Arena", () => Task.CompletedTask) },
            [nameof(FilterBar.OnClearAll)] = EventCallback.Factory.Create(this, () => { })
        });
        Assert.Contains("aria-label=\"Filters\"", html);
        Assert.Contains("<input id=\"search\" />", html);
        Assert.Contains("Arena", html);
        Assert.Contains("Clear filters", html);
    }

    [Fact]
    public async Task AdminTable_RendersClickableRowsAndEmptyState()
    {
        RenderFragment header = b => b.AddMarkupContent(0, "<th>Name</th>");
        RenderFragment<string> row = item => b => b.AddMarkupContent(0, $"<td>{item}</td>");
        var html = await Render<AdminTable<string>>(new()
        {
            [nameof(AdminTable<string>.Items)] = new[] { "x2-finish" },
            [nameof(AdminTable<string>.HeaderContent)] = header,
            [nameof(AdminTable<string>.RowTemplate)] = row,
            [nameof(AdminTable<string>.OnRowClick)] = EventCallback.Factory.Create<MudBlazor.TableRowClickEventArgs<string>>(this, () => { }),
            [nameof(AdminTable<string>.Paged)] = false
        });
        Assert.Contains("vt-admin-table", html);
        Assert.Contains("<td>x2-finish</td>", html);
        Assert.Contains("vt-clickable", html);

        var empty = await Render<AdminTable<string>>(new()
        {
            [nameof(AdminTable<string>.Items)] = Array.Empty<string>(),
            [nameof(AdminTable<string>.HeaderContent)] = header,
            [nameof(AdminTable<string>.RowTemplate)] = row,
            [nameof(AdminTable<string>.EmptyTitle)] = "No installations",
            [nameof(AdminTable<string>.Paged)] = false
        });
        Assert.Contains("vt-empty", empty);
        Assert.Contains("No installations", empty);
    }

    [Fact]
    public void ChartPalette_LeadsWithTrackLines()
    {
        Assert.Equal(["#1F4FE0", "#E5322D", "#12A5D6", "#C98A4B"], ChartColors.Palette.Take(4));
        Assert.Equal("", ChartColors.SparklinePoints([null, null], 100, 20));
    }

    [Fact]
    public void TrackGeometry_WalksTheOvalAnticlockwiseFromTheHomeStraight()
    {
        var (startX, startY) = TrackGeometry.At(0);
        Assert.Equal(TrackGeometry.Width / 2, startX, 3);
        Assert.Equal(TrackGeometry.Height - TrackGeometry.Inset, startY, 3);
        var (halfX, halfY) = TrackGeometry.At(0.5);
        Assert.Equal(TrackGeometry.Width / 2, halfX, 3);
        Assert.Equal(TrackGeometry.Inset, halfY, 3);
        Assert.True(TrackGeometry.At(0.25).X > TrackGeometry.Width / 2);
        Assert.Equal(TrackGeometry.At(0), TrackGeometry.At(1));
    }

    [Fact]
    public void TrackGeometry_TurnsPursuitLinesToTheMiddleOfTheStraights()
    {
        // A 250 m track: finish, 200 m line after 50 m, green after 110 m, 100 m line after 150 m, red 15 m before the finish.
        double[] points = [0, 50 / 250.0, 110 / 250.0, 150 / 250.0, 235 / 250.0];
        var rotation = TrackGeometry.Rotation(points);
        Assert.Equal(235 / 250.0, rotation, 6);
        var (redX, redY) = TrackGeometry.At(235 / 250.0 - rotation);
        var (greenX, greenY) = TrackGeometry.At(110 / 250.0 - rotation);
        Assert.Equal(TrackGeometry.Width / 2, redX, 3);
        Assert.Equal(TrackGeometry.Height - TrackGeometry.Inset, redY, 3);
        Assert.Equal(TrackGeometry.Width / 2, greenX, 3);
        Assert.Equal(TrackGeometry.Inset, greenY, 3);
        var (finishX, finishY) = TrackGeometry.At(0 - rotation);
        Assert.True(finishX > TrackGeometry.Width / 2);
        Assert.Equal(TrackGeometry.Height - TrackGeometry.Inset, finishY, 3);
    }

    [Fact]
    public void TrackGeometry_KeepsTheCourseStartWithoutPursuitLines()
    {
        Assert.Equal(0, TrackGeometry.Rotation([0, 0.2]));
        Assert.Equal(0, TrackGeometry.Rotation([0, 0.5]));
    }

    [Fact]
    public async Task TrackDiagram_DrawsOneArcPerSegmentAndMarksTimedPoints()
    {
        var html = await Render<TrackDiagram>(new()
        {
            [nameof(TrackDiagram.Segments)] = (IReadOnlyList<TrackDiagram.Segment>)
            [
                new("Finish", "200 m", 50, true, false),
                new("200 m", "Finish", 200, false, true)
            ],
            [nameof(TrackDiagram.Label)] = "Layout"
        });
        Assert.Equal(2, Count(html, "class=\"vt-track-segment\""));
        Assert.Equal(1, Count(html, "vt-track-point timed"));
        Assert.Equal(2, Count(html, "<circle"));
        Assert.Contains("aria-label=\"Layout\"", html);
    }

    private static int Count(string text, string value) => (text.Length - text.Replace(value, "").Length) / value.Length;

    private static async Task<string> Render<TComponent>(Dictionary<string, object?> parameters) where TComponent : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
    }
}

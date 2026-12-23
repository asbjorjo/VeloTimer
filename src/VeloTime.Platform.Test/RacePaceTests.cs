using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Conditions;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using RacePacePage = VeloTime.WebUI.Mud.Client.Pages.RacePace;

namespace VeloTime.Platform.Test;

/// <summary>The Race pace page, its routes and its times (docs/race-pace-plan.md, phase 1).</summary>
public sealed class RacePaceTests
{
    private static readonly Guid Track = Guid.Parse("7ac00000-0000-4000-8000-000000000001");
    private static readonly Guid Pursuit = Guid.Parse("7ac00000-0000-4000-8000-000000000002");
    private static readonly Guid Rider = Guid.Parse("7ac00000-0000-4000-8000-000000000003");

    [Theory]
    [InlineData(293.84, "4:53.8")]
    [InlineData(59.96, "1:00.0")] // rounds up into the next minute
    [InlineData(65.04, "1:05.0")]
    public void Times_are_to_a_tenth(double seconds, string text) => Assert.Equal(text, RacePaceFormat.Time(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Laps_are_seconds_until_a_minute()
    {
        Assert.Equal("18.1", RacePaceFormat.Lap(TimeSpan.FromSeconds(18.06)));
        Assert.Equal("1:00.0", RacePaceFormat.Lap(TimeSpan.FromSeconds(59.97)));
    }

    [Theory]
    [InlineData("4:53.8", 293.8)]
    [InlineData(" 4:53,8 ", 293.8)]
    [InlineData("293.8", 293.8)]
    [InlineData("4:5", 245d)]
    [InlineData("4:73", null)]
    [InlineData("1:2:3", null)]
    [InlineData("-5", null)]
    [InlineData("fast", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Targets_are_read_as_people_write_them(string? text, double? seconds)
    {
        if (seconds is null) Assert.Null(RacePaceFormat.Parse(text));
        else Assert.Equal(seconds.Value, RacePaceFormat.Parse(text)!.Value, 9);
    }

    [Fact]
    public void The_request_becomes_a_query()
    {
        Assert.Equal($"api/me/items/{Pursuit:D}/race-pace", RacePaceRoutes.Url(null, new(Pursuit)));
        Assert.Equal($"api/riders/{Rider:D}/items/{Pursuit:D}/race-pace?start=Standing&lapMetres=333.33&target=293.8&include={Track:D}&exclude={Rider:D}"
                + "&referenceElevation=1887&referenceTemperature=297.15",
            RacePaceRoutes.Url(Rider, new(Pursuit, RaceStarts.Standing, null, 333.33, 293.8, [Track], [Rider],
                new RiderConditionsReference(Elevation: 1887, Temperature: 297.15))));
        Assert.Equal($"api/me/items/{Pursuit:D}/race-pace?referenceConditions=Current", RacePaceRoutes.Url(null, new(Pursuit, Air: new(Current: true))));
        Assert.Equal($"api/riders/{Rider:D}/items/{Pursuit:D}/race-efforts/{Track:D}", RacePaceRoutes.MarkUrl(Rider, Pursuit, Track));
        Assert.Equal("me/race-pace", RacePaceRoutes.Page(null));
        Assert.Equal($"coach/riders/{Rider:D}/race-pace", RacePaceRoutes.Page(Rider));
    }

    [Fact]
    public async Task The_page_shows_the_time_its_range_the_laps_and_the_efforts()
    {
        var pace = new FakeRacePaceService(Track);
        var html = await RenderAsync(pace);

        var request = Assert.Single(pace.Calls).Request;
        Assert.Equal((Pursuit, Track), (request.StatisticsItemId, request.TrackId!.Value)); // not the 200 m
        Assert.Null(request.Start); // the efforts decide
        Assert.Contains("data-testid=\"race-pace-expected\"", html);
        Assert.Contains("From 3 efforts", html);
        Assert.Contains("About 8 in 10 races should land here", html);
        Assert.Contains("Left out: behind someone", html);
        Assert.Contains("Left out: other kind of start", html);
        Assert.Equal(3, html.Split("data-used=\"true\"").Length - 1);
        Assert.Equal(16, html[html.IndexOf("race-pace-schedule", StringComparison.Ordinal)..html.IndexOf("race-pace-efforts", StringComparison.Ordinal)].Split("<tr>").Length - 2);
        Assert.Contains("MET Norway", html);
        Assert.DoesNotContain("race-pace-thin-air", html);
    }

    [Fact]
    public async Task Much_thinner_air_than_in_the_efforts_warns_about_altitude()
    {
        var pace = new FakeRacePaceService(Track);
        for (var i = 0; i < pace.Efforts.Count; i++) pace.Efforts[i] = pace.Efforts[i] with { Density = 1.31 };
        Assert.Contains("race-pace-thin-air", await RenderAsync(pace));
    }

    [Theory]
    [InlineData(NoRacePaceReasons.Outdoor, "This track is outdoors")]
    [InlineData(NoRacePaceReasons.AirDensity, "The air at this track is not known")]
    [InlineData(NoRacePaceReasons.NoEfforts, "Choose a flying start")]
    public async Task Without_a_prediction_the_page_says_why(string reason, string text)
    {
        var html = await RenderAsync(new FakeRacePaceService(Track) { NoneReason = reason });
        Assert.Contains(text, html);
        Assert.DoesNotContain("race-pace-expected", html);
    }

    [Fact]
    public async Task Without_our_tracks_the_page_asks_for_the_lap_and_the_air()
    {
        var pace = new FakeRacePaceService(Track);
        var html = await RenderAsync(pace, facilities: []);
        Assert.Empty(pace.Calls);
        Assert.Contains("data-testid=\"race-pace-lap\"", html);
        Assert.Contains("data-testid=\"conditions-reference-values\"", html);
        Assert.Contains("Enter the air and select Apply", html);
    }

    [Fact]
    public async Task Failures_and_riders_without_such_results_have_their_own_text()
    {
        Assert.Contains("The race pace could not be loaded.", await RenderAsync(new FakeRacePaceService(Track) { Failure = new HttpRequestException("down") }));
        Assert.Contains("No results to build on yet", await RenderAsync(new FakeRacePaceService(Track), pursuit: false));
    }

    [Fact]
    public async Task A_start_nobody_chose_is_left_to_the_efforts_again_when_the_air_changes()
    {
        var pace = new FakeRacePaceService(Track) { NoneReason = NoRacePaceReasons.AirDensity }; // answers Flying, with nothing to go by
        await using var provider = Services(pace);
        await using var renderer = new PageRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.StartAsync();
            pace.NoneReason = null;
            await renderer.Select("race-pace-air").ValueChanged.InvokeAsync("current");
            Assert.Null(pace.Calls[^1].Request.Start);
            Assert.Equal(RaceStarts.Standing, renderer.Select("race-pace-start").Value);

            await renderer.Select("race-pace-start").ValueChanged.InvokeAsync(RaceStarts.Flying);
            await renderer.Select("race-pace-air").ValueChanged.InvokeAsync("average");
            Assert.Equal(RaceStarts.Flying, pace.Calls[^1].Request.Start);
        });
    }

    [Fact]
    public async Task Older_results_can_be_marked_as_races()
    {
        var pace = new FakeRacePaceService(Track);
        await using var provider = Services(pace);
        await using var renderer = new PageRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.StartAsync();
            var section = renderer.Components<VeloTime.WebUI.Mud.Client.Components.Ui.PageSection>().Single(s => s.TestId == "race-pace-races");
            Assert.False(section.Expanded);
            await section.ExpandedChanged.InvokeAsync(true);
            Assert.Equal(10, renderer.Rows("data-race").Count); // the rest behind Show more
            var old = renderer.Rows("data-race")[^1];
            Assert.DoesNotContain(old, pace.Raced);
            await renderer.Components<MudToggleIconButton>().Last().ToggledChanged.InvokeAsync(true);
            Assert.Contains(old, pace.Raced);
        });
    }

    private static async Task<string> RenderAsync(FakeRacePaceService pace, FacilityView[]? facilities = null, bool pursuit = true)
    {
        await using var provider = Services(pace, facilities, pursuit);
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(DisplayTestRendering.Parameters<RacePacePage>())).ToHtmlString()));
    }

    private static ServiceProvider Services(FakeRacePaceService pace, FacilityView[]? facilities = null, bool pursuit = true)
    {
        var best = new RiderPersonalResultDTO(Guid.NewGuid(), Guid.NewGuid(), Track, DateTimeOffset.UtcNow, TimeSpan.FromSeconds(290), 13.8, 4000);
        List<RiderPersonalBestDTO> items = [new(Guid.NewGuid(), "200 m", 200, false, 9, best)];
        if (pursuit) items.Add(new(Pursuit, "4000 m", 4000, false, 5, best));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton<IRacePaceService>(pace);
        services.AddSingleton<IFacilityConditionsService>(new FakeFacilityConditionsService());
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IHomeFacilityService>((_, _) => (Guid?)null));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IRiderSessionService>((method, _) => method.Name switch
        {
            nameof(IRiderSessionService.GetPersonalBestsAsync) => new RiderPersonalBestsDTO(items, 0, 0),
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
        {
            nameof(IFacilityService.GetVisibleFacilitiesAsync) =>
                (IEnumerable<FacilityView>)(facilities ?? [new FacilityView { Id = Track, Name = "Arena", TimeZone = "Europe/Oslo" }]),
            _ => throw new NotSupportedException(method.Name)
        }));
        return services.BuildServiceProvider();
    }

    /// <summary>Renders the page so that its components' own callbacks can be called.</summary>
    private sealed class PageRenderer(IServiceProvider services, ILoggerFactory logger) : Microsoft.AspNetCore.Components.RenderTree.Renderer(services, logger)
    {
        private int root;
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        protected override Task UpdateDisplayAsync(in Microsoft.AspNetCore.Components.RenderTree.RenderBatch batch) => Task.CompletedTask;
        protected override void HandleException(Exception exception) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception);

        public Task StartAsync()
        {
            root = AssignRootComponentId(new CascadingValue<EffectiveDisplaySettings>());
            return RenderRootComponentAsync(root, DisplayTestRendering.Parameters<RacePacePage>());
        }

        private IEnumerable<Microsoft.AspNetCore.Components.RenderTree.RenderTreeFrame> Frames(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames.Array[i];
                yield return frame;
                if (frame.FrameType == Microsoft.AspNetCore.Components.RenderTree.RenderTreeFrameType.Component)
                    foreach (var child in Frames(frame.ComponentId)) yield return child;
            }
        }

        public IEnumerable<T> Components<T>() => Frames(root)
            .Where(frame => frame.FrameType == Microsoft.AspNetCore.Components.RenderTree.RenderTreeFrameType.Component).Select(frame => frame.Component).OfType<T>();

        public MudSelect<string> Select(string testId) => Components<MudSelect<string>>().Single(s => s.UserAttributes["data-testid"] as string == testId);

        public List<Guid> Rows(string attribute) => Frames(root)
            .Where(frame => frame.FrameType == Microsoft.AspNetCore.Components.RenderTree.RenderTreeFrameType.Attribute && frame.AttributeName == attribute)
            .Select(frame => Guid.Parse(frame.AttributeValue.ToString()!)).ToList();
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://localhost/", "https://localhost/me/race-pace");
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }
}

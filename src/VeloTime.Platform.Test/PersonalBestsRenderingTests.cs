using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using PersonalBestsPage = VeloTime.WebUI.Mud.Client.Pages.PersonalBests;

namespace VeloTime.Platform.Test;

public sealed class PersonalBestsRenderingTests
{
    private static readonly DateTimeOffset End = new(2026, 11, 28, 17, 5, 0, TimeSpan.Zero);
    private static readonly Guid FacilityId = Guid.Parse("9b000000-0000-4000-8000-000000000001");
    private static readonly Guid Lap = Guid.Parse("9b000000-0000-4000-8000-000000000002");
    private static readonly Guid Kilo = Guid.Parse("9b000000-0000-4000-8000-000000000003");

    [Fact]
    public async Task PersonalBests_ShowEachItemsBestWithWhenAndWhereAndTheLapTotals()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(new RiderPersonalBestsDTO(
        [
            new(Lap, "Lap", 0, true, 4812, new(Guid.NewGuid(), Guid.NewGuid(), FacilityId, End, TimeSpan.FromSeconds(17.982), 250 / 17.982, 250)),
            new(Kilo, "1000m", 1000, false, 12, new(Guid.NewGuid(), Guid.NewGuid(), FacilityId, End.AddDays(-30), TimeSpan.FromSeconds(64.25), 1000 / 64.25, 1000)),
        ], 4812, 4812 * 250d)));

        Assert.Contains("Personal bests", html);
        Assert.Contains("data-list=\"personal-bests\"", html);
        Assert.Contains("0:17.982", html);
        Assert.Contains("1:04.250", html);
        Assert.Contains("4,812", html); // lap count
        Assert.Contains("1,203 km", html); // 1,203,000 m reads in km
        Assert.Contains("4,812 results", html);
        Assert.Contains("Velodrome NYC", html);
        // When: the facility's local time (New York, 5 h behind UTC), not the visitor's display zone (UTC here).
        Assert.Matches(@"11/28/2026\s12:05\sPM", html);
        Assert.Contains("aria-expanded=\"false\"", html); // top 10 lists open on click
    }

    [Fact]
    public async Task PersonalBests_ShowAnEmptyStateWithoutResults()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(new RiderPersonalBestsDTO([], 0, 0)));

        Assert.Contains("No valid results yet", html);
        Assert.DoesNotContain("data-list=\"personal-bests\"", html);
    }

    [Fact]
    public async Task PowerBests_ShowTheBestPerDurationWithWhenAndWhere()
    {
        var session = Guid.NewGuid();
        var devices = new FakeDeviceRecordingService
        {
            PowerBests = new([new(TimeSpan.FromSeconds(1), 1104, End, session, FacilityId), new(TimeSpan.FromMinutes(20), 254.4, End, session, FacilityId)],
                [new(session, FacilityId, End, [new(TimeSpan.FromSeconds(1), 1104, End), new(TimeSpan.FromMinutes(20), 254.4, End)])], Truncated: true)
        };

        var html = System.Net.WebUtility.HtmlDecode(await Render(new([], 0, 0), devices));

        Assert.Contains("data-list=\"power-bests\"", html); // also for a rider without timed results
        Assert.Contains("Peak (1 s)", html);
        Assert.Contains("1,104 W", html);
        Assert.Contains("20 min", html);
        Assert.Contains("254 W", html);
        Assert.Contains("Velodrome NYC", html);
        Assert.Matches(@"11/28/2026\s12:05\sPM", html);
        Assert.Contains("From the latest 1 sessions with power.", html);
    }

    [Fact]
    public async Task PowerBests_AreLeftOutWithoutPowerAndSayWhenTheyFail()
    {
        Assert.DoesNotContain("data-testid=\"power-bests\"", await Render(new([], 0, 0)));
        // A Statistics API without the route yet, during a rollout.
        Assert.DoesNotContain("data-testid=\"power-bests\"", await Render(new([], 0, 0), new FakeDeviceRecordingService
            { ReadFailure = new HttpRequestException("not found", null, System.Net.HttpStatusCode.NotFound) }));
        var failed = await Render(new([], 0, 0), new FakeDeviceRecordingService { ReadFailure = new HttpRequestException("down") });
        Assert.Contains("The best power could not be loaded.", failed);
        Assert.Contains("data-testid=\"personal-totals\"", failed);
    }

    private static async Task<string> Render(RiderPersonalBestsDTO bests, FakeDeviceRecordingService? devices = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton<IDeviceRecordingService>(devices ?? new FakeDeviceRecordingService());
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IRiderSessionService>((method, _) => method.Name switch
        {
            nameof(IRiderSessionService.GetPersonalBestsAsync) => bests,
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
        {
            nameof(IFacilityService.GetVisibleFacilitiesAsync) =>
                (IEnumerable<FacilityView>)[new FacilityView { Id = FacilityId, Name = "Velodrome NYC", TimeZone = "America/New_York" }],
            _ => throw new NotSupportedException(method.Name)
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(DisplayTestRendering.Parameters<PersonalBestsPage>())).ToHtmlString());
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/personal-bests");
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static rendering");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static rendering");
    }
}

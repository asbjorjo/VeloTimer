using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using InstallationPage = VeloTime.WebUI.Mud.Client.Pages.Admin.InstallationLoopHealth;
using OverviewPage = VeloTime.WebUI.Mud.Client.Pages.Admin.LoopHealth;

namespace VeloTime.Platform.Test;

public sealed class LoopHealthRenderingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid InstallationId = Guid.Parse("8a1d1b7e-0000-4000-8000-000000000001");
    private static readonly Guid FinishId = Guid.Parse("8a1d1b7e-0000-4000-8000-000000000002");
    private static readonly Guid StartId = Guid.Parse("8a1d1b7e-0000-4000-8000-000000000003");
    private static readonly Guid TransponderId = Guid.Parse("8a1d1b7e-0000-4000-8000-000000000004");

    private static readonly IReadOnlyList<double?> Trend = [10, 12, null, 14, 13, 12, 11, 10, 12, 13, 15, 14];

    private static LoopHealthOverview Overview() => new(Now, 3600,
    [
        new LoopHealthInstallation(InstallationId, "arena-agent", "Arena", Now.AddSeconds(-5),
        [
            new LoopHealthCurrent(FinishId, "finish", "Finish", Now.AddSeconds(-10), 14, true, 40, 12, 2, 0, Trend),
            new LoopHealthCurrent(StartId, "start", "", null, null, null, 0, 0, 0, 0, Enumerable.Repeat<double?>(null, 12).ToList())
        ], Guid.NewGuid(), "Active", "1.0.0", null, null, AgentHealth.Online)
    ]);

    [Theory]
    [InlineData(-10, true, 40, 12, LoopHealthState.WeakReads)]
    [InlineData(-10, true, 19, 12, LoopHealthState.Ok)]
    [InlineData(-10, false, 40, 0, LoopHealthState.NoTimeSync)]
    [InlineData(-121, true, 40, 0, LoopHealthState.Stale)]
    [InlineData(-10, null, 40, 8, LoopHealthState.Ok)]
    public void State_FollowsTheRunbookRules(int secondsAgo, bool? synchronised, int passings, int lowStrength, LoopHealthState expected) =>
        Assert.Equal(expected, LoopHealthView.State(new LoopHealthCurrent(FinishId, "finish", "", Now.AddSeconds(secondsAgo), 1, synchronised,
            passings, lowStrength, 0, 0, []), Now));

    [Fact]
    public void State_IsNoStatusWithoutSamples() =>
        Assert.Equal(LoopHealthState.NoStatus, LoopHealthView.State(Overview().Installations[0].Loops[1], Now));

    [Fact]
    public void Sparkline_SkipsGapsAndScalesToTheBox()
    {
        var points = LoopHealthView.SparklinePoints([0, null, 10], 100, 20).Split(' ');
        Assert.Equal(["0,20", "100,0"], points);
        Assert.Equal("", LoopHealthView.SparklinePoints([null, null], 100, 20));
    }

    [Theory]
    [InlineData(1, 300, 600, "t")]
    [InlineData(24, 300, 14400, "t")]
    [InlineData(24 * 7, 3600, 28 * 3600, "d")]
    public void ChartOptions_SpaceAboutSixLabelsOnBucketBoundaries(int hours, int bucketSeconds, int spacingSeconds, string format)
    {
        var options = LoopHealthView.ChartOptions(TimeSpan.FromHours(hours), TimeSpan.FromSeconds(bucketSeconds));
        Assert.Equal(TimeSpan.FromSeconds(spacingSeconds), options.TimeLabelSpacing);
        Assert.Equal(format, options.TimeLabelFormat);
        Assert.False(options.ShowDataMarkers);
    }

    [Fact]
    public async Task Overview_RendersLoopsStatusChipsSparklinesAndLinks()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render<OverviewPage>(ParameterView.Empty, Series()));

        Assert.Contains("Loop health", html);
        Assert.Contains("Arena (arena-agent)", html);
        Assert.Contains($"/admin/timing/installations/{InstallationId}/loop-health", html);
        Assert.Contains("data-state=\"WeakReads\"", html);
        Assert.Contains("Weak reads", html);
        Assert.Contains("data-state=\"NoStatus\"", html);
        Assert.Contains("start", html); // A loop without a description shows its decoder loop ID.
        Assert.Contains("30%", html); // 12 of 40 passings flagged low strength.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<polyline"));
        Assert.Matches(@"11/28/2026 11:59:50\sAM \+00:00 \[UTC\]", html);
        Assert.Equal("/admin/timing/loop-health", Assert.Single(typeof(OverviewPage).GetCustomAttributes(typeof(RouteAttribute), true).Cast<RouteAttribute>()).Template);
        // Timing.View is the entry gate: timing.view or timing.manage on any facility (access-control phase 2).
        Assert.Equal("Timing.View", Assert.Single(typeof(OverviewPage).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Policy);
        Assert.Equal("Timing.View", Assert.Single(typeof(InstallationPage).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Policy);
    }

    [Fact]
    public async Task Installation_ForAFacilityTimingViewer_IsReadOnly()
    {
        var facility = Guid.NewGuid();
        var viewer = TestAccessRendering.FacilityUser(
            (VeloTime.Module.Access.Interface.AccessPermissions.TimingView, facility),
            (VeloTime.Module.Access.Interface.AccessPermissions.TranspondersView, facility));
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(InstallationPage.Id)] = InstallationId });

        var html = System.Net.WebUtility.HtmlDecode(await Render<InstallationPage>(parameters, Series(), user: viewer));
        Assert.Contains("HT-24422 (Club chip)", html);
        // No installation editor and no link into the platform-only transponder status page.
        Assert.DoesNotContain($"href=\"/admin/timing/installations/{InstallationId}\"", html);
        Assert.DoesNotContain($"/transponders/{TransponderId}", html);

        var platform = System.Net.WebUtility.HtmlDecode(await Render<InstallationPage>(parameters, Series()));
        Assert.Contains($"href=\"/admin/timing/installations/{InstallationId}\"", platform);
    }

    [Fact]
    public async Task Installation_RendersOnlyChartsWithDataAndTheWeakTransponders()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render<InstallationPage>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(InstallationPage.Id)] = InstallationId }), Series()));

        Assert.Contains("Loop health history: Arena", html);
        foreach (var chart in new[] { "noise", "strength", "passings", "transponders", "hits", "temperature" })
            Assert.Contains($"data-chart=\"{chart}\"", html);
        // No agent declared a shared scale, and no voltage or sync was reported.
        foreach (var chart in new[] { "snr", "voltage", "sync" })
            Assert.DoesNotContain($"data-chart=\"{chart}\"", html);
        Assert.Contains("Decoder temperature (°C)", html);
        Assert.Contains($"/transponders/{TransponderId}", html);
        Assert.Contains("HT-24422 (Club chip)", html);
        Assert.Contains("75%", html);
        Assert.Contains("2 of 3", html);
        Assert.Equal("/admin/timing/installations/{Id:guid}/loop-health",
            Assert.Single(typeof(InstallationPage).GetCustomAttributes(typeof(RouteAttribute), true).Cast<RouteAttribute>()).Template);
    }

    [Fact]
    public async Task Installation_ShowsAnEmptyStateWithoutData()
    {
        var empty = new LoopHealthSeries(InstallationId, Now.AddDays(-1), Now, 300, [new LoopHealthLoopSeries(FinishId, "finish", "Finish", [])]);
        var html = System.Net.WebUtility.HtmlDecode(await Render<InstallationPage>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(InstallationPage.Id)] = InstallationId }), empty, []));

        Assert.Contains("No status samples or passings in this range.", html);
        Assert.Contains("No transponders were flagged in this range.", html);
        Assert.DoesNotContain("data-chart=", html);
    }

    private static LoopHealthSeries Series()
    {
        static LoopHealthBucket Bucket(DateTimeOffset start, double noise) => new(start, 60, noise - 2, noise, noise + 2, 308, 308.5, 309,
            null, null, null, 4, 0, 0, 20, 3, 1, 0, 5, 2, 1, 80, 45, 30, null);
        return new LoopHealthSeries(InstallationId, Now.AddDays(-1), Now, 300,
        [
            new LoopHealthLoopSeries(FinishId, "finish", "Finish", [Bucket(Now.AddMinutes(-10), 12), Bucket(Now.AddMinutes(-5), 14)])
        ]);
    }

    private static async Task<string> Render<TPage>(ParameterView parameters, LoopHealthSeries series,
        IReadOnlyList<LoopHealthTransponder>? transponders = null, System.Security.Claims.ClaimsPrincipal? user = null) where TPage : IComponent
    {
        transponders ??= [new LoopHealthTransponder(TransponderId, "MylapsProChip", "106187718", "HT-24422", "Club chip", 4, 3, 1, 0, 0.75, 3, 2)];
        var services = new ServiceCollection();
        services.AddTestAuthenticationState(user ?? TestAccessRendering.PlatformAdministrator());
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton<UnsavedChangesTracker>();
        services.AddTestAdminFacilityChoice();
        // The Loop health page offers a facility picker over the facilities the user may view timing at.
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
        {
            nameof(IFacilityService.GetFacilitiesAsync) => (IEnumerable<FacilityView>)[],
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<ILoopHealthAdministrationService>((method, arguments) => method.Name switch
        {
            nameof(ILoopHealthAdministrationService.GetOverviewAsync) => Overview(),
            nameof(ILoopHealthAdministrationService.GetSeriesAsync) => series,
            nameof(ILoopHealthAdministrationService.GetTranspondersAsync) => transponders,
            _ => throw new NotSupportedException(method.Name)
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(DisplayTestRendering.Parameters<TPage>(parameters))).ToHtmlString());
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/timing/loop-health");
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static rendering");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static rendering");
    }
}

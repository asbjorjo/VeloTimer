using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Export.Interface;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

/// <summary>The account page's export connections (docs/session-export-plan.md phase 2).</summary>
public sealed class ExportConnectionsRenderingTests
{
    private static readonly Guid Arena = Guid.NewGuid();
    private static readonly Guid Red = Guid.NewGuid();

    [Fact]
    public async Task ShowsReconnectAndTheCallbackOutcome()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(ExportConnectionStatus.ReconnectNeeded, "/me/account?tab=security&export=scope_missing"));

        Assert.Contains("Send sessions to other services", html);
        Assert.Contains("Strava", html);
        Assert.Contains("Reconnect needed", html);
        Assert.Contains("data-testid=\"export-connect\"", html);
        Assert.Contains("data-testid=\"export-reconnect-help\"", html);
        Assert.Contains("data-testid=\"export-disconnect\"", html); // the stored grant can still be removed
        Assert.Contains("VeloTime needs permission to upload activities", html);
    }

    [Fact]
    public async Task ShowsDisconnectWhileConnected()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(ExportConnectionStatus.Connected, "/me/account?tab=security&export=connected"));

        Assert.Contains("data-testid=\"export-disconnect\"", html);
        Assert.Contains("Strava is connected", html);
        Assert.DoesNotContain("export-reconnect-help", html);
    }

    [Fact]
    public async Task OffersAutoExportOnlyWhereTheDeploymentSupportsIt()
    {
        var html = await Render(ExportConnectionStatus.Connected, "/me/account?tab=security", autoExport: true);
        Assert.Contains("data-testid=\"export-auto-switch\"", html);
        Assert.Contains("Send new sessions automatically", System.Net.WebUtility.HtmlDecode(html));

        Assert.DoesNotContain("export-auto-switch", await Render(ExportConnectionStatus.Connected, "/me/account?tab=security"));
    }

    [Fact]
    public async Task ListsTheSavedLapPointsAutomaticSendsUse()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(ExportConnectionStatus.Connected, "/me/account?tab=security", autoExport: true,
            lapPoints: [new(Arena, [Red]), new(Guid.NewGuid(), [Guid.NewGuid()])]));

        Assert.Contains("<strong>Arena</strong>: Red", html);
        Assert.DoesNotContain("Finish", html);
        Assert.Contains("the points you saved are not timed now", html);
        Assert.Contains("aria-label=\"Use the lap line at Arena\"", html);
        Assert.DoesNotContain("export-lap-choices", await Render(ExportConnectionStatus.Connected, "/me/account?tab=security", autoExport: true));

        // Reads that time out leave out the names, not the section.
        var slow = await Render(ExportConnectionStatus.Connected, "/me/account?tab=security", autoExport: true, lapPoints: [new(Arena, [Red])], facilitiesTimeOut: true);
        Assert.Contains("export-auto-switch", slow);
        Assert.Contains("<strong>Facility</strong>", slow);
    }

    [Fact]
    public async Task RendersNothingWhenNoServiceIsSetUp()
    {
        var html = await Render(null, "/me/account?tab=security");
        Assert.DoesNotContain("export-connections", html);
    }

    private static async Task<string> Render(ExportConnectionStatus? status, string path, bool autoExport = false,
        ExportLapPointsDTO[]? lapPoints = null, bool facilitiesTimeOut = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager>(new TestNavigation(path));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IExportService>((method, _) => method.Name switch
        {
            nameof(IExportService.GetConnectionsAsync) => status is { } value
                ? (IReadOnlyList<ExportConnectionDTO>)[new(ExportProviders.Strava, value, DateTimeOffset.UnixEpoch, "42", autoExport, autoExport)]
                : (IReadOnlyList<ExportConnectionDTO>)[],
            nameof(IExportService.GetLapPointsAsync) => (IReadOnlyList<ExportLapPointsDTO>)(lapPoints ?? []),
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
        {
            _ when facilitiesTimeOut => throw new TaskCanceledException(),
            nameof(IFacilityService.GetFacilitiesAsync) => (IEnumerable<FacilityView>)[new FacilityView { Id = Arena, Name = "Arena" }],
            nameof(IFacilityService.GetLapPointsAsync) => (IReadOnlyList<SessionLapPointView>)[new(Guid.NewGuid(), "Finish", true), new(Red, "Red", false)],
            _ => throw new NotSupportedException(method.Name)
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<ExportConnections>()).ToHtmlString());
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation(string path) => Initialize("http://localhost/", "http://localhost" + path);
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static rendering");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static rendering");
    }
}

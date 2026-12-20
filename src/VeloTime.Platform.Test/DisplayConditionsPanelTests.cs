using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor.Services;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components.Displays;

namespace VeloTime.Platform.Test;

/// <summary>The info screen conditions panel (docs/atmospheric-conditions-plan.md, phase 2), in the display's language.</summary>
public class DisplayConditionsPanelTests
{
    private static readonly DisplayConditionsDTO Hall = new(true, new DateTimeOffset(2026, 12, 20, 14, 12, 0, TimeSpan.Zero), 1.172, true, 1.184,
        99790, 100240, 295.15, 0.5, 266.35, 4.2, 225, "MET Norway", "https://www.met.no/en");

    [Fact]
    public async Task Hall_panel_shows_density_against_the_mean_pressure_and_temperatures_in_norwegian()
    {
        var html = await Render(Panel(DisplayPanelStatus.Ok, conditions: Hall), DisplayLanguage.NorwegianBokmal);
        Assert.Contains("data-panel-kind=\"conditions\"", html);
        Assert.Contains("Forhold nå", html);
        Assert.Contains("1,172", html);
        Assert.Contains("−1,0", html);
        Assert.Contains("998", html);
        Assert.Contains("Temperatur i hallen", html);
        Assert.Contains("22,0", html);
        Assert.Contains("−6,8", html);
        Assert.Contains("MET Norway (CC BY 4.0)", html);
    }

    [Fact]
    public async Task Outdoor_panel_shows_wind_and_sea_level_pressure_without_elevation()
    {
        var outdoor = Hall with { Indoor = false, Pressure = null, AirDensity = null, AirDensityEstimated = false, Temperature = 266.35 };
        var html = await Render(Panel(DisplayPanelStatus.Ok, conditions: outdoor), DisplayLanguage.English);
        Assert.Contains("At sea level", html);
        Assert.Contains("From SW", html);
        Assert.DoesNotContain("screen-conditions-density", html);
    }

    [Fact]
    public async Task Panel_without_conditions_says_why()
    {
        var html = await Render(Panel(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoConditions), DisplayLanguage.English);
        Assert.Contains("This facility shows no conditions yet", html);
    }

    private static DisplayContentPanelDTO Panel(DisplayPanelStatus status, DisplayPanelStatusReason? reason = null,
        DisplayConditionsDTO? conditions = null) =>
        new(Guid.NewGuid(), 0, DisplayPanelKind.Conditions, null, new(), status, reason, Conditions: conditions);

    private static async Task<string> Render(DisplayContentPanelDTO panel, DisplayLanguage language)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<DisplayPanel>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(DisplayPanel.Panel)] = panel,
                [nameof(DisplayPanel.Format)] = DisplayFormat.For(language, "Europe/Oslo"),
                [nameof(DisplayPanel.AssetUrl)] = (Func<Guid, string>)(id => $"/assets/{id}"),
            }));
            await root.QuiescenceTask;
            return System.Net.WebUtility.HtmlDecode(root.ToHtmlString());
        });
    }
}

using System.Globalization;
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

namespace VeloTime.Platform.Test;

/// <summary>The condition values shown for the reference the rider's times are adjusted to.</summary>
public class ConditionsReferenceValuesTests
{
    private static readonly Guid Hall = Guid.Parse("c0de0000-0000-4000-8000-000000000001");
    private static readonly Guid Track = Guid.Parse("c0de0000-0000-4000-8000-000000000002");
    private static readonly DateTimeOffset Hour = new(2026, 12, 23, 13, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Each_track_shows_its_values_and_where_they_come_from()
    {
        var html = await Render(new("Own", "Current", null, null, null, true, Facilities:
        [
            new(Hall, "Current", 1.172, true, 99790, 295.15, 0.45, Hour),
            new(Track, "Average", 1.251, false, null, null, null, null),
        ]));
        Assert.Contains("1.172 kg/m³ · 998 hPa · 22.0 °C · Humidity 45 %", html);
        Assert.Contains("current (from 13:00)", html);
        Assert.Single(html.Split("Estimated from the hall").Skip(1));
        // Values the track did not have are left out, not shown as zero.
        Assert.Contains(">1.251 kg/m³<", html);
        Assert.Contains("average over the period", html);
    }

    [Fact]
    public async Task Custom_values_show_nothing_here() =>
        Assert.DoesNotContain("conditions-reference-used", await Render(new("Custom", null, null, 1.2, null, false)));

    private static async Task<string> Render(RiderConditionsReferenceDTO reference)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var root = await renderer.RenderComponentAsync<ConditionsReferenceValues>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ConditionsReferenceValues.Reference)] = reference,
                [nameof(ConditionsReferenceValues.When)] = (Func<Guid, DateTimeOffset, string>)((_, time) => time.ToString("HH:mm")),
            }));
            return System.Net.WebUtility.HtmlDecode(root.ToHtmlString());
        });
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("The static renderer has no browser connection.");
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("The static renderer has no browser connection.");
    }
}

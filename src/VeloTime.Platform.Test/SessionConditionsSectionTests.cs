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
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

public class SessionConditionsSectionTests
{
    private static readonly Guid Hall = Guid.Parse("c0de0000-0000-4000-8000-000000000001");
    private static readonly Guid Session = Guid.Parse("c0de0000-0000-4000-8000-0000000000aa");
    private static readonly Guid Rider = Guid.Parse("c0de0000-0000-4000-8000-0000000000bb");

    [Fact]
    public async Task Hall_session_shows_density_against_the_mean_its_range_and_the_credit()
    {
        var html = await Render(new RiderSessionConditionsDTO(Session, Hall, "Indoor", 2, 1.172, 1.170, 1.174, true, 1.184,
            99790, 295.15, 0.5, "Typical", 275.25, 0.765), riderId: null);
        Assert.Contains("data-testid=\"session-conditions\"", html);
        Assert.Contains("1.172", html);
        Assert.Contains("−1.0 % vs. 30-day mean", html);
        Assert.Contains("1.170–1.174 during the session", html);
        Assert.Contains("Estimated from the hall's typical temperature", html);
        Assert.Contains("998", html);
        Assert.Contains("Hall temperature", html);
        Assert.Contains("data-testid=\"session-conditions-outside\"", html);
        Assert.Contains("href=\"me/conditions\"", html);
        Assert.Contains("MET Norway", html);
        Assert.Contains("https://creativecommons.org/licenses/by/4.0/", html);
    }

    [Fact]
    public async Task Coach_view_links_to_the_riders_analysis_and_outdoor_hides_the_outside_tile()
    {
        var html = await Render(new RiderSessionConditionsDTO(Session, Hall, "Outdoor", 1, 1.251, 1.251, 1.251, false, null,
            100400, 278.15, 0.8, "MetForecast", 278.15, 0.8), riderId: Rider);
        Assert.Contains($"href=\"coach/riders/{Rider:D}/conditions\"", html);
        Assert.DoesNotContain("vs. 30-day mean", html);
        Assert.DoesNotContain("during the session", html);
        Assert.DoesNotContain("data-testid=\"session-conditions-outside\"", html);
    }

    [Fact]
    public async Task Nothing_shows_without_conditions()
    {
        Assert.DoesNotContain("session-conditions", await Render(null, riderId: null));
    }

    private static async Task<string> Render(RiderSessionConditionsDTO? conditions, Guid? riderId)
    {
        var fake = new FakeRiderConditionsService();
        if (conditions is not null) fake.Sessions[Session] = conditions;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<IRiderConditionsService>(fake);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var display = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US");
        var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                RenderFragment section = b =>
                {
                    b.OpenComponent<SessionConditionsSection>(0);
                    b.AddComponentParameter(1, nameof(SessionConditionsSection.SessionId), Session);
                    b.AddComponentParameter(2, nameof(SessionConditionsSection.RiderId), riderId);
                    b.CloseComponent();
                };
                var root = await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(CascadingValue<EffectiveDisplaySettings>.Value)] = display,
                    [nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent)] = section
                }));
                await root.QuiescenceTask;
                return System.Net.WebUtility.HtmlDecode(root.ToHtmlString());
            });
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous;
        }
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("The static renderer has no browser connection.");
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("The static renderer has no browser connection.");
    }
}

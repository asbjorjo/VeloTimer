using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Conditions.Interface;
using VeloTime.WebUI.Mud.Client.Conditions;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

public class FacilityConditionsSectionTests
{
    private static readonly Guid Hall = Guid.Parse("c0de0000-0000-4000-8000-000000000001");
    private static readonly DateTimeOffset Hour = new(2026, 12, 20, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Indoor_hall_shows_estimated_density_against_the_mean_and_the_outside_temperature()
    {
        var html = await Render(new FacilityConditionsDTO
        {
            FacilityId = Hall, Environment = ConditionsEnvironment.Indoor, Time = Hour, UpdatedAt = Hour.AddMinutes(12),
            Pressure = 99790, PressureSeaLevel = 100240, Temperature = 295.15, RelativeHumidity = 0.5,
            TemperatureSource = ConditionsSourceKind.Typical, OutsideTemperature = 275.25, OutsideRelativeHumidity = 0.765,
            WindSpeed = 4.2, WindFromDirection = 225, AirDensity = 1.172, AirDensityEstimated = true, AirDensityMean = 1.184,
        });
        Assert.Contains("data-testid=\"facility-conditions\"", html);
        Assert.Contains("1.172", html);
        Assert.Contains("−1.0 % vs. 30-day mean", html);
        Assert.Contains("Estimated from the hall's typical temperature", html);
        Assert.Contains("998", html);
        Assert.Contains("Hall temperature", html);
        Assert.Contains("22.0", html);
        Assert.Contains("data-testid=\"conditions-outside\"", html);
        Assert.Contains("2.1", html);
        Assert.DoesNotContain("data-testid=\"conditions-wind\"", html);
        Assert.Contains("MET Norway", html);
        Assert.Contains("https://creativecommons.org/licenses/by/4.0/", html);
    }

    [Fact]
    public async Task Outdoor_track_shows_the_weather_and_the_wind()
    {
        var html = await Render(new FacilityConditionsDTO
        {
            FacilityId = Hall, Environment = ConditionsEnvironment.Outdoor, Time = Hour, UpdatedAt = Hour,
            PressureSeaLevel = 101380, Temperature = 266.35, RelativeHumidity = 0.82,
            TemperatureSource = ConditionsSourceKind.MetForecast, OutsideTemperature = 266.35, OutsideRelativeHumidity = 0.82,
            WindSpeed = 2.6, WindFromDirection = 20,
        });
        Assert.Contains("data-testid=\"conditions-wind\"", html);
        Assert.Contains("From NNE", html);
        Assert.Contains("At sea level", html);
        Assert.DoesNotContain("data-testid=\"conditions-density\"", html);
        Assert.DoesNotContain("data-testid=\"conditions-outside\"", html);
    }

    [Fact]
    public async Task Hall_sensor_values_are_marked_as_measured_and_a_sensor_alone_drops_the_MET_credit()
    {
        var html = await Render(new FacilityConditionsDTO
        {
            FacilityId = Hall, Environment = ConditionsEnvironment.Indoor, Time = Hour, UpdatedAt = Hour,
            Pressure = 99010, PressureSource = ConditionsSourceKind.FacilitySensor, Temperature = 291.25, RelativeHumidity = 0.46,
            TemperatureSource = ConditionsSourceKind.FacilitySensor, AirDensity = 1.181, Attribution = null,
        });
        Assert.Contains("Humidity 46 % · Measured at the track", html);
        Assert.Contains("990", html);
        Assert.DoesNotContain("Estimated from", html);
        Assert.DoesNotContain("data-testid=\"conditions-outside\"", html);
        Assert.DoesNotContain("MET Norway", html);
    }

    [Fact]
    public async Task Nothing_shows_without_conditions()
    {
        Assert.DoesNotContain("facility-conditions", await Render(null));
    }

    [Theory]
    [InlineData(266.35, "en-US", "−6.8")]
    [InlineData(266.35, "nb-NO", "−6,8")]
    [InlineData(273.11, "en-US", "0.0")]
    [InlineData(273.20, "en-US", "0.1")]
    public void Temperatures_use_a_true_minus_and_never_show_minus_zero(double kelvin, string culture, string expected) =>
        Assert.Equal(expected, ConditionsFormat.Temperature(kelvin, CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void Map_card_line_labels_sea_level_pressure_when_the_elevation_is_unknown()
    {
        var services = new ServiceCollection().AddLogging().AddLocalization(options => options.ResourcesPath = "Resources");
        using var provider = services.BuildServiceProvider();
        var localizer = provider.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<VeloTime.WebUI.Mud.Client.SharedResource>>();
        var culture = CultureInfo.GetCultureInfo("en-US");
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = culture;
        try
        {
            var outdoor = new FacilityConditionsDTO
            {
                FacilityId = Hall, Environment = ConditionsEnvironment.Outdoor, PressureSeaLevel = 101380,
                OutsideTemperature = 266.35, WindSpeed = 2.6, WindFromDirection = 20,
            };
            Assert.Equal("1,014 hPa at sea level · −6.8 °C · 2.6 m/s NNE", ConditionsFormat.Summary(outdoor, culture, localizer));
            var hall = new FacilityConditionsDTO
            {
                FacilityId = Hall, Environment = ConditionsEnvironment.Indoor, Pressure = 99790, PressureSeaLevel = 100240,
                Temperature = 295.15, OutsideTemperature = 275.25, AirDensity = 1.172,
            };
            Assert.Equal("1.172 kg/m³ · 998 hPa · Hall 22.0 °C · Outside 2.1 °C", ConditionsFormat.Summary(hall, culture, localizer));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public async Task Admin_section_names_the_track_sensor_and_says_where_the_values_come_from()
    {
        var html = await Render<FacilityConditionsAdminSection>(new FakeFacilityConditionsService(),
            FakeFacilityConditionsAdminService.HallWithSensor(Hall, Hour));
        Assert.Contains("Sensor at the track", html);
        Assert.Contains("the track's sensor where it reported", html);
        Assert.Contains("Partly estimated from the hall's typical values", html);
        Assert.DoesNotContain("Estimated from the hall's typical temperature", html);
    }

    [Fact]
    public async Task Admin_section_shows_the_source_what_is_missing_and_the_charts()
    {
        var admin = FakeFacilityConditionsAdminService.Hall(Hall, Hour);
        admin.Status[Hall].IndoorTemperature = null;
        admin.Status[Hall].Sources[0].LastError = "MET answered 429.";
        var html = await Render<FacilityConditionsAdminSection>(new FakeFacilityConditionsService(), admin);
        Assert.Contains("data-testid=\"facility-conditions\"", html);
        Assert.Contains("Shown to riders", html);
        Assert.Contains("MET Norway forecast", html);
        Assert.Contains("721", html);
        Assert.Contains("MET answered 429.", html);
        Assert.Contains("Enter the hall's typical temperature", html);
        Assert.DoesNotContain("Set the map pin", html);
        Assert.Contains("Air density (g/m³)", html);
        Assert.Contains("Air pressure at the track (hPa)", html);
        Assert.Contains("https://creativecommons.org/licenses/by/4.0/", html);
        Assert.Equal([(Hall, "hour")], admin.HistoryCalls);
        Assert.Contains("MET Norway station observations", html);
        Assert.Contains("OSLO - BLINDERN (SN18700), 3.4 km away", html);
        Assert.Contains("data-testid=\"conditions-observations\"", html);
        Assert.Contains("Fetch station observations from", html);
    }

    [Fact]
    public async Task Admin_section_asks_for_the_pin_and_shows_hidden_conditions()
    {
        var admin = new FakeFacilityConditionsAdminService();
        admin.Status[Hall] = new FacilityConditionsStatusDTO
        {
            FacilityId = Hall, Enabled = false, HasLocation = false, Environment = ConditionsEnvironment.Outdoor,
        };
        var html = await Render<FacilityConditionsAdminSection>(new FakeFacilityConditionsService(), admin);
        Assert.Contains("Hidden from riders", html);
        Assert.Contains("Set the map pin to start fetching the weather.", html);
        Assert.Contains("No source yet.", html);
        Assert.Contains("No stored conditions in this period.", html);
        Assert.Contains("Air pressure at sea level (hPa)", html);
        Assert.DoesNotContain("conditions-observations", html);
    }

    private static Task<string> Render(FacilityConditionsDTO? conditions)
    {
        var fake = new FakeFacilityConditionsService();
        if (conditions is not null) fake.Conditions[Hall] = conditions;
        return Render<FacilityConditionsSection>(fake, new FakeFacilityConditionsAdminService());
    }

    private static async Task<string> Render<TSection>(FakeFacilityConditionsService fake, FakeFacilityConditionsAdminService admin)
        where TSection : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<IFacilityConditionsService>(fake);
        services.AddSingleton<IFacilityConditionsAdminService>(admin);
        services.AddSingleton<NavigationManager, TestNavigation>();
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
                    b.OpenComponent<TSection>(0);
                    b.AddComponentParameter(1, nameof(FacilityConditionsSection.FacilityId), Hall);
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

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/facilities");
    }
}

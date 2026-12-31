using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using VeloTime.Module.Export;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Conditions;

namespace VeloTime.Platform.Test;

/// <summary>The conditions line the session page writes for a manual send matches the one Export writes itself
/// (api/export-contract.md "Conditions").</summary>
public sealed class ExportConditionsLineTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 17, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("en-US", "FacilitySensor", 294.55, 0.452, 101_325.0, 1.1842, false,
        "Conditions: 21.4 °C, humidity 45 %, 1,013 hPa, air density 1.184 kg/m³. Weather data: MET Norway (CC BY 4.0)")]
    [InlineData("nb-NO", "Typical", 295.15, 0.5, 99_790.0, 1.172, true,
        "Forhold: 22,0 °C (vanlig), 998 hPa, lufttetthet 1,172 kg/m³ (anslått). Værdata: MET Norway (CC BY 4.0)")]
    [InlineData("en-US", "Typical", 295.15, null, null, 1.172, true,
        "Conditions: 22.0 °C (typical), air density 1.172 kg/m³ (estimated). Weather data: MET Norway (CC BY 4.0)")]
    [InlineData("nb-NO", "MetForecast", 266.4, 0.8, 100_400.0, 1.31, false,
        "Forhold: −6,8 °C, luftfuktighet 80 %, 1 004 hPa, lufttetthet 1,310 kg/m³. Værdata: MET Norway (CC BY 4.0)")]
    [InlineData("en-US", "FacilitySensor", 295.15, 0.5, 99_790.0, 1.172, true, // the hall's humidity is assumed
        "Conditions: 22.0 °C, 998 hPa, air density 1.172 kg/m³ (estimated). Weather data: MET Norway (CC BY 4.0)")]
    [InlineData("en-US", "FacilitySensor", 295.15, 0.5, null, null, false, // no density to tell whether it is
        "Conditions: 22.0 °C. Weather data: MET Norway (CC BY 4.0)")]
    [InlineData("en-US", null, null, 0.5, null, null, false, null)]
    public void TheSessionPageLineMatchesExportsOwn(string culture, string? source, double? temperature, double? humidity, double? pressure,
        double? density, bool estimated, string? expected)
    {
        var conditions = new RiderSessionConditionsDTO(Guid.NewGuid(), Guid.NewGuid(), source == "MetForecast" ? "Outdoor" : "Indoor", 1, density, density, density, estimated, null,
            pressure, temperature, humidity, source, null, null);
        var settings = new ExportTextSettings(culture.StartsWith("nb") ? "nb" : "en", culture, "m", "km/h");
        var session = new RiderSessionSummaryDTO(Guid.NewGuid(), Guid.NewGuid(), Start, Start.AddSeconds(20), TimeSpan.FromSeconds(20),
            TimeSpan.FromSeconds(20), 250, 12.5, 12.5, 0, []);
        var samples = new RiderSessionSamplesDTO([new(Start, Start.AddSeconds(20), TimeSpan.FromSeconds(20), 250, 12.5)], false);
        var without = ExportActivityText.Build(session, samples, "Arena", settings).Description.Split('\n');
        var exported = ExportActivityText.Build(session, samples, "Arena", settings, conditions: conditions).Description.Split('\n')
            .Except(without).SingleOrDefault();

        var services = new ServiceCollection().AddLogging().AddLocalization(options => options.ResourcesPath = "Resources");
        using var provider = services.BuildServiceProvider();
        var localizer = provider.GetRequiredService<IStringLocalizer<VeloTime.WebUI.Mud.Client.SharedResource>>();
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            Assert.Equal(exported, ExportConditionsLine.Format(conditions, localizer, CultureInfo.GetCultureInfo(culture)));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
        // Norwegian groups thousands with a no-break space.
        Assert.Equal(expected, exported?.Replace('\u00a0', ' ').Replace('\u202f', ' '));
    }
}

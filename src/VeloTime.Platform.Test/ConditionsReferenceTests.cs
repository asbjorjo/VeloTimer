using VeloTime.WebUI.Mud.Client.Conditions;

namespace VeloTime.Platform.Test;

/// <summary>The rider analysis reference the WebUI sends (api/rider-sessions-contract.md, "Conditions").</summary>
public class ConditionsReferenceTests
{
    private static readonly Guid Item = Guid.Parse("c0de0000-0000-4000-8000-0000000000a1");
    private static readonly Guid Track = Guid.Parse("c0de0000-0000-4000-8000-0000000000c2");

    [Fact]
    public void The_default_adds_nothing_to_the_url()
    {
        Assert.Equal($"api/me/items/{Item:D}/conditions?limit=200", RiderConditionsRoutes.AnalysisUrl(Item));
        Assert.Equal("", new RiderConditionsReference().Query());
    }

    [Fact]
    public void A_track_and_custom_values_go_in_invariant_si_units()
    {
        Assert.Equal($"&referenceFacilityId={Track:D}&referenceConditions=Current", new RiderConditionsReference(Track, true).Query());
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("nb-NO");
        try
        {
            Assert.Equal("&referenceElevation=100&referenceSeaLevelPressure=101325&referenceTemperature=293.15&referenceHumidity=0.5",
                new RiderConditionsReference(Elevation: 100, SeaLevelPressure: 101325, Temperature: 293.15, RelativeHumidity: 0.5).Query());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    [InlineData(null, null, null, null, 1.2, null, 1.2)]
    [InlineData(0d, null, null, null, null, null, 1.2250)]
    [InlineData(1000d, null, null, 293.15, null, null, 1.0680)]
    [InlineData(null, 100000d, null, 293.15, null, 0.5, 1.1831)]
    [InlineData(100d, null, 101325d, 293.15, null, null, 1.1901)]
    public void The_preview_matches_the_analysis(double? elevation, double? pressure, double? seaLevel, double? temperature,
        double? density, double? humidity, double expected)
    {
        var reference = new RiderConditionsReference(AirDensity: density, Elevation: elevation, Pressure: pressure,
            SeaLevelPressure: seaLevel, Temperature: temperature, RelativeHumidity: humidity);
        Assert.Equal(expected, ConditionsReferenceDensity.Of(reference)!.Value, 3);
    }

    [Fact]
    public void The_picker_sends_minus_fifty_celsius_inside_the_analysis_range()
    {
        var reference = ConditionsReferencePicker.BuildFor(CustomInput.ElevationTemperature, 0, -50, null, null, null, null)!;
        Assert.Equal(223.15, reference.Temperature);
        Assert.Contains("referenceTemperature=223.15&", reference.Query() + "&");
    }

    [Fact]
    public void The_picker_refuses_values_that_give_an_implausible_density()
    {
        Assert.Null(ConditionsReferencePicker.BuildFor(CustomInput.PressureTemperature, null, 60, 400, null, null, null));
        Assert.NotNull(ConditionsReferencePicker.BuildFor(CustomInput.PressureTemperature, null, 20, 1000, null, null, null));
    }
}

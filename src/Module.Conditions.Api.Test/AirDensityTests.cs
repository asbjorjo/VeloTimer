using VeloTime.Module.Conditions.Interface;

namespace VeloTime.Module.Conditions.Api.Test;

public class AirDensityTests
{
    [Fact]
    public void Dry_standard_atmosphere_gives_the_standard_sea_level_density()
    {
        Assert.Equal(AirDensity.StandardSeaLevel, AirDensity.Of(101325, 288.15, 0), 3);
    }

    [Fact]
    public void Humid_air_is_lighter_than_dry_air()
    {
        var dry = AirDensity.Of(101325, 293.15, 0);
        var humid = AirDensity.Of(101325, 293.15, 1);
        Assert.True(humid < dry);
        // 20 °C, saturated: about 1.194 kg/m³ against 1.204 dry.
        Assert.Equal(1.204, dry, 3);
        Assert.Equal(1.194, humid, 3);
    }

    [Fact]
    public void Saturation_vapour_pressure_matches_reference_values()
    {
        Assert.Equal(611.2, AirDensity.SaturationVapourPressure(AirDensity.ZeroCelsius), 1);
        // Reference 2339 Pa at 20 °C; the Magnus fit stays within half a percent.
        Assert.InRange(AirDensity.SaturationVapourPressure(293.15), 2327, 2351);
    }

    [Fact]
    public void Station_pressure_falls_with_elevation()
    {
        Assert.Equal(101325, AirDensity.StationPressure(101325, 0, 288.15), 6);
        // ISA at 1000 m is 89875 Pa; the reduction with the temperature at the station gives about the same.
        Assert.InRange(AirDensity.StationPressure(101325, 1000, 281.65), 89775, 89975);
    }
}

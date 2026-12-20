using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Model;
using VeloTime.Module.Conditions.Service;

namespace VeloTime.Module.Conditions.Api.Test;

public class EffectiveConditionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 14, 35, 0, TimeSpan.Zero);

    private static ConditionsReading Reading(DateTimeOffset time, double pressureSeaLevel = 101325, double temperature = 275.15) => new()
    {
        SourceId = Guid.Empty,
        FacilityId = Guid.Empty,
        Time = time,
        FetchedAt = time.AddMinutes(30),
        Temperature = temperature,
        RelativeHumidity = 0.8,
        PressureSeaLevel = pressureSeaLevel,
        WindSpeed = 4,
        WindFromDirection = 225,
    };

    private static ConditionsFacility Facility(ConditionsEnvironment environment, double? elevation = 10,
        double? indoorTemperature = null, double? indoorHumidity = null) => new()
    {
        Id = Guid.NewGuid(),
        Latitude = 58.9,
        Longitude = 5.7,
        Elevation = elevation,
        Environment = environment,
        IndoorTemperature = indoorTemperature,
        IndoorRelativeHumidity = indoorHumidity,
    };

    [Fact]
    public void Outdoor_facility_uses_the_weather()
    {
        var latest = Reading(Now.AddMinutes(-35));
        var conditions = EffectiveConditions.Compute(Facility(ConditionsEnvironment.Outdoor), latest, [latest], Now)!;
        Assert.Equal(275.15, conditions.Temperature);
        Assert.Equal(0.8, conditions.RelativeHumidity);
        Assert.Equal(ConditionsSourceKind.MetForecast, conditions.TemperatureSource);
        Assert.False(conditions.AirDensityEstimated);
        Assert.Equal(AirDensity.Of(conditions.Pressure!.Value, 275.15, 0.8), conditions.AirDensity!.Value, 9);
        Assert.True(conditions.Pressure < 101325);
        Assert.Equal(4, conditions.WindSpeed);
    }

    [Fact]
    public void Indoor_hall_never_shows_the_outside_temperature_as_its_own()
    {
        var latest = Reading(Now.AddMinutes(-35));
        var conditions = EffectiveConditions.Compute(Facility(ConditionsEnvironment.Indoor), latest, [latest], Now)!;
        Assert.Null(conditions.Temperature);
        Assert.Null(conditions.AirDensity);
        Assert.Equal(275.15, conditions.OutsideTemperature);
        Assert.NotNull(conditions.Pressure);
    }

    [Fact]
    public void Indoor_hall_with_typical_values_gets_an_estimated_density()
    {
        var latest = Reading(Now.AddMinutes(-35));
        var hall = Facility(ConditionsEnvironment.Indoor, indoorTemperature: 295.15);
        var conditions = EffectiveConditions.Compute(hall, latest, [latest], Now)!;
        Assert.Equal(295.15, conditions.Temperature);
        Assert.Equal(EffectiveConditions.DefaultIndoorRelativeHumidity, conditions.RelativeHumidity);
        Assert.Equal(ConditionsSourceKind.Typical, conditions.TemperatureSource);
        Assert.True(conditions.AirDensityEstimated);
        Assert.Equal(AirDensity.Of(conditions.Pressure!.Value, 295.15, 0.5), conditions.AirDensity!.Value, 9);
    }

    [Fact]
    public void Without_elevation_only_sea_level_pressure_and_no_density()
    {
        var latest = Reading(Now.AddMinutes(-35));
        var conditions = EffectiveConditions.Compute(Facility(ConditionsEnvironment.Outdoor, elevation: null), latest, [latest], Now)!;
        Assert.Null(conditions.Pressure);
        Assert.Null(conditions.AirDensity);
        Assert.Equal(101325, conditions.PressureSeaLevel);
    }

    [Fact]
    public void Old_readings_and_switched_off_facilities_show_nothing()
    {
        var stale = Reading(Now.AddHours(-4));
        Assert.Null(EffectiveConditions.Compute(Facility(ConditionsEnvironment.Outdoor), stale, [stale], Now));
        var latest = Reading(Now.AddMinutes(-35));
        var off = Facility(ConditionsEnvironment.Outdoor);
        off.ConditionsOff = true;
        Assert.Null(EffectiveConditions.Compute(off, latest, [latest], Now));
        Assert.Null(EffectiveConditions.Compute(Facility(ConditionsEnvironment.Outdoor), null, [], Now));
    }

    [Fact]
    public void Mean_needs_a_day_of_readings()
    {
        var facility = Facility(ConditionsEnvironment.Outdoor);
        var window = Enumerable.Range(0, EffectiveConditions.MeanMinimumReadings - 1)
            .Select(hours => Reading(Now.AddHours(-hours - 1), 100000 + hours * 50)).ToList();
        Assert.Null(EffectiveConditions.Compute(facility, window[0], window, Now)!.AirDensityMean);
        window.Add(Reading(Now.AddHours(-30), 102000));
        var conditions = EffectiveConditions.Compute(facility, window[0], window, Now)!;
        var expected = window.Select(reading => EffectiveConditions.Density(facility, reading)!.Value).Average();
        Assert.Equal(expected, conditions.AirDensityMean!.Value, 9);
    }
}

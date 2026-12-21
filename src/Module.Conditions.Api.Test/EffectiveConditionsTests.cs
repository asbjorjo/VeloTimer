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
        var conditions = EffectiveConditions.Compute(Facility(ConditionsEnvironment.Outdoor), latest, null, Now)!;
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
        var conditions = EffectiveConditions.Compute(Facility(ConditionsEnvironment.Indoor), latest, null, Now)!;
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
        var conditions = EffectiveConditions.Compute(hall, latest, null, Now)!;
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
        var conditions = EffectiveConditions.Compute(Facility(ConditionsEnvironment.Outdoor, elevation: null), latest, null, Now)!;
        Assert.Null(conditions.Pressure);
        Assert.Null(conditions.AirDensity);
        Assert.Equal(101325, conditions.PressureSeaLevel);
    }

    [Fact]
    public void Old_readings_and_switched_off_facilities_show_nothing()
    {
        var stale = Reading(Now.AddHours(-4));
        Assert.Null(EffectiveConditions.Compute(Facility(ConditionsEnvironment.Outdoor), stale, null, Now));
        var latest = Reading(Now.AddMinutes(-35));
        var off = Facility(ConditionsEnvironment.Outdoor);
        off.ConditionsOff = true;
        Assert.Null(EffectiveConditions.Compute(off, latest, null, Now));
        Assert.Null(EffectiveConditions.Compute(Facility(ConditionsEnvironment.Outdoor), null, null, Now));
    }

    [Fact]
    public void Mean_needs_a_day_of_readings()
    {
        var facility = Facility(ConditionsEnvironment.Outdoor);
        var latest = Reading(Now.AddMinutes(-35));
        var window = new ConditionsWindow { FacilityId = facility.Id, Count = EffectiveConditions.MeanMinimumReadings - 1, MeanPressure = 100000, MeanOutdoorDensity = 1.25 };
        Assert.Null(EffectiveConditions.Compute(facility, latest, window, Now)!.AirDensityMean);
        window.Count = EffectiveConditions.MeanMinimumReadings;
        Assert.Equal(1.25, EffectiveConditions.Compute(facility, latest, window, Now)!.AirDensityMean);
    }

    [Fact]
    public void Indoor_mean_is_the_density_at_the_mean_pressure_with_the_typical_values()
    {
        var hall = Facility(ConditionsEnvironment.Indoor, indoorTemperature: 295.15, indoorHumidity: 0.4);
        var latest = Reading(Now.AddMinutes(-35));
        var window = new ConditionsWindow { FacilityId = hall.Id, Count = 100, MeanPressure = 100500, MeanOutdoorDensity = 1.3 };
        var conditions = EffectiveConditions.Compute(hall, latest, window, Now)!;
        Assert.Equal(AirDensity.Of(100500, 295.15, 0.4), conditions.AirDensityMean!.Value, 9);
        // Density is linear in pressure at a fixed temperature and humidity, so this is the mean of the hourly densities.
        var hourly = new[] { 99500.0, 101500.0 }.Select(pressure => AirDensity.Of(pressure, 295.15, 0.4)).Average();
        Assert.Equal(hourly, AirDensity.Of(100500, 295.15, 0.4), 12);
    }

    [Fact]
    public void Hall_without_typical_values_has_no_mean()
    {
        var window = new ConditionsWindow { Count = 100, MeanPressure = 100500, MeanOutdoorDensity = 1.3 };
        Assert.Null(EffectiveConditions.Compute(Facility(ConditionsEnvironment.Indoor), Reading(Now.AddMinutes(-35)), window, Now)!.AirDensityMean);
    }

    private static SensorConditions Sensor(ConditionsEnvironment placement, double? temperature, double? humidity, double? pressure,
        int minutesAgo = 1) => new()
    {
        SourceId = Guid.NewGuid(),
        Placement = placement,
        Time = Now.AddMinutes(-minutesAgo),
        Temperature = temperature,
        RelativeHumidity = humidity,
        Pressure = pressure,
    };

    [Fact]
    public void Outdoor_track_takes_its_own_sensor_but_not_one_inside()
    {
        var facility = Facility(ConditionsEnvironment.Outdoor);
        var met = Reading(Now.AddMinutes(-35));
        var inside = Sensor(ConditionsEnvironment.Indoor, 295.15, 0.3, 99_500);
        var conditions = EffectiveConditions.Compute(facility, met, [inside], null, null, Now)!;
        // A sensor indoors says nothing about the air on an outdoor track, but its pressure holds outside too.
        Assert.Equal(ConditionsSourceKind.MetForecast, conditions.TemperatureSource);
        Assert.Equal(275.15, conditions.Temperature);
        Assert.Equal(ConditionsSourceKind.FacilitySensor, conditions.PressureSource);
        Assert.Equal(99_500, conditions.Pressure);

        var outside = Sensor(ConditionsEnvironment.Outdoor, 274.15, null, 99_600);
        conditions = EffectiveConditions.Compute(facility, met, [inside, outside], null, null, Now)!;
        Assert.Equal(ConditionsSourceKind.FacilitySensor, conditions.TemperatureSource);
        Assert.Equal(274.15, conditions.Temperature);
        // No humidity from the sensor: MET's outdoors.
        Assert.Equal(0.8, conditions.RelativeHumidity);
        Assert.Equal(99_600, conditions.Pressure);
        Assert.Equal(AirDensity.Of(99_600, 274.15, 0.8), conditions.AirDensity!.Value, 9);
        Assert.False(conditions.AirDensityEstimated);
    }

    [Fact]
    public void Hall_sensor_without_humidity_gives_an_estimated_density()
    {
        var facility = Facility(ConditionsEnvironment.Indoor, indoorHumidity: 0.35);
        var sensor = Sensor(ConditionsEnvironment.Indoor, 292.15, null, 99_800);
        var conditions = EffectiveConditions.Compute(facility, null, [sensor], null, null, Now)!;
        Assert.Equal(ConditionsSourceKind.FacilitySensor, conditions.TemperatureSource);
        Assert.Equal(0.35, conditions.RelativeHumidity);
        Assert.True(conditions.AirDensityEstimated);

        sensor = Sensor(ConditionsEnvironment.Indoor, 292.15, 0.42, 99_800);
        Assert.False(EffectiveConditions.Compute(facility, null, [sensor], null, null, Now)!.AirDensityEstimated);
    }

    [Fact]
    public void Stale_sensors_are_ignored_and_nothing_recent_shows_nothing()
    {
        var facility = Facility(ConditionsEnvironment.Indoor, indoorTemperature: 293.15);
        var stale = Sensor(ConditionsEnvironment.Indoor, 290.15, 0.4, 99_000, minutesAgo: 16);
        Assert.Null(EffectiveConditions.Compute(facility, null, [stale], null, null, Now));
        var conditions = EffectiveConditions.Compute(facility, Reading(Now.AddMinutes(-35)), [stale], null, null, Now)!;
        Assert.Equal(ConditionsSourceKind.Typical, conditions.TemperatureSource);
    }

    [Fact]
    public void Indoor_mean_mixes_the_hall_sensor_with_the_forecast_pressure()
    {
        var facility = Facility(ConditionsEnvironment.Indoor);
        var sensor = Sensor(ConditionsEnvironment.Indoor, 291.15, 0.45, null);
        var window = new ConditionsWindow { FacilityId = facility.Id, Count = 30, MeanPressure = 100_000, MeanTemperature = 275, MeanRelativeHumidity = 0.8 };
        var sensorWindow = new SensorWindow { SourceId = sensor.SourceId, Hours = 30, MeanTemperature = 292.15, MeanRelativeHumidity = 0.5 };
        var conditions = EffectiveConditions.Compute(facility, Reading(Now.AddMinutes(-35)), [sensor], window,
            new Dictionary<Guid, SensorWindow> { [sensor.SourceId] = sensorWindow }, Now)!;
        Assert.Equal(ConditionsSourceKind.MetForecast, conditions.PressureSource);
        Assert.Equal(AirDensity.Of(100_000, 292.15, 0.5), conditions.AirDensityMean!.Value, 9);

        // Too little sensor history: no mean rather than one from other sources.
        sensorWindow.Hours = 10;
        conditions = EffectiveConditions.Compute(facility, Reading(Now.AddMinutes(-35)), [sensor], window,
            new Dictionary<Guid, SensorWindow> { [sensor.SourceId] = sensorWindow }, Now)!;
        Assert.Null(conditions.AirDensityMean);
    }
}

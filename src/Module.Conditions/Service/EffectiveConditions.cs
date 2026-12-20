using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Model;

namespace VeloTime.Module.Conditions.Service;

/// <summary>
/// Combines a facility's readings and settings into what riders meet (docs/atmospheric-conditions-plan.md, "Effective
/// conditions"). Outdoors the weather is the conditions. Indoors pressure comes from the weather, temperature and
/// humidity from the hall's typical values; without them indoor density is unknown.
/// </summary>
public static class EffectiveConditions
{
    /// <summary>A reading older than this is not shown.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromHours(3);
    /// <summary>The window of the mean density.</summary>
    public static readonly TimeSpan MeanWindow = TimeSpan.FromDays(30);
    /// <summary>Hours of readings the mean needs before it is shown.</summary>
    public const int MeanMinimumReadings = 24;
    /// <summary>Hall humidity assumed when an admin gave a temperature but no humidity; humidity moves density little.</summary>
    public const double DefaultIndoorRelativeHumidity = 0.5;

    /// <summary>
    /// The conditions now from the latest reading and the sums of the last 30 days; null when the facility shows none,
    /// or the latest reading is too old.
    /// </summary>
    public static FacilityConditionsDTO? Compute(ConditionsFacility facility, ConditionsReading? latest,
        ConditionsWindow? window, DateTimeOffset now)
    {
        if (facility.ConditionsOff || latest is null || now - latest.FetchedAt > MaximumAge) return null;
        var (temperature, humidity, source) = Air(facility, latest);
        var pressure = StationPressure(facility, latest);
        var density = Density(facility, latest);
        return new FacilityConditionsDTO
        {
            FacilityId = facility.Id,
            Environment = facility.Environment,
            Time = latest.Time,
            UpdatedAt = latest.FetchedAt,
            Pressure = pressure,
            PressureSeaLevel = latest.PressureSeaLevel,
            Temperature = temperature,
            RelativeHumidity = humidity,
            TemperatureSource = source,
            OutsideTemperature = latest.Temperature,
            OutsideRelativeHumidity = latest.RelativeHumidity,
            WindSpeed = latest.WindSpeed,
            WindFromDirection = latest.WindFromDirection,
            AirDensity = density,
            AirDensityEstimated = density is not null && source == ConditionsSourceKind.Typical,
            AirDensityMean = density is null ? null : Mean(facility, window),
        };
    }

    /// <summary>
    /// The conditions riders met during the hour of <paramref name="reading"/>, with the facility's settings today (the
    /// same rule as <see cref="Compute"/>, without the age limit and the mean).
    /// </summary>
    public static FacilityConditionsHourDTO Hour(ConditionsFacility facility, ConditionsReading reading)
    {
        var (temperature, humidity, source) = Air(facility, reading);
        var density = Density(facility, reading);
        return new FacilityConditionsHourDTO
        {
            FacilityId = facility.Id,
            Time = reading.Time,
            Environment = facility.Environment,
            Pressure = StationPressure(facility, reading),
            Temperature = temperature,
            RelativeHumidity = humidity,
            TemperatureSource = source,
            OutsideTemperature = reading.Temperature,
            OutsideRelativeHumidity = reading.RelativeHumidity,
            AirDensity = density,
            AirDensityEstimated = density is not null && source == ConditionsSourceKind.Typical,
        };
    }

    /// <summary>
    /// The mean density over the window, from at least a day of readings. Outdoors it is the mean of the stored densities.
    /// Indoors the typical temperature and humidity are fixed, so density is linear in pressure and the density at the
    /// mean pressure is the mean density.
    /// </summary>
    public static double? Mean(ConditionsFacility facility, ConditionsWindow? window)
    {
        if (window is null || window.Count < MeanMinimumReadings) return null;
        if (facility.Environment == ConditionsEnvironment.Outdoor) return window.MeanOutdoorDensity;
        return facility.IndoorTemperature is { } indoor
            ? AirDensity.Of(window.MeanPressure, indoor, facility.IndoorRelativeHumidity ?? DefaultIndoorRelativeHumidity)
            : null;
    }

    /// <summary>The density riders met at the time of <paramref name="reading"/>; null when it cannot be known.</summary>
    public static double? Density(ConditionsFacility facility, ConditionsReading reading)
    {
        var (temperature, humidity, _) = Air(facility, reading);
        return StationPressure(facility, reading) is { } pressure && temperature is { } kelvin && humidity is { } fraction
            ? AirDensity.Of(pressure, kelvin, fraction)
            : null;
    }

    /// <summary>The pressure at the track: the sea-level pressure brought up the outside air column to the elevation.</summary>
    public static double? StationPressure(ConditionsFacility facility, ConditionsReading reading) =>
        facility.Elevation is { } elevation ? AirDensity.StationPressure(reading.PressureSeaLevel, elevation, reading.Temperature) : null;

    private static (double? Temperature, double? Humidity, ConditionsSourceKind? Source) Air(ConditionsFacility facility,
        ConditionsReading reading) =>
        facility.Environment == ConditionsEnvironment.Outdoor
            ? (reading.Temperature, reading.RelativeHumidity, ConditionsSourceKind.MetForecast)
            : facility.IndoorTemperature is { } indoor
                ? (indoor, facility.IndoorRelativeHumidity ?? DefaultIndoorRelativeHumidity, ConditionsSourceKind.Typical)
                : (null, null, null);
}

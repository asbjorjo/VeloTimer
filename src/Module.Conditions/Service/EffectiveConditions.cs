using System.Linq.Expressions;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Model;

namespace VeloTime.Module.Conditions.Service;

/// <summary>
/// Combines a facility's readings and settings into what riders meet (docs/atmospheric-conditions-plan.md, "Effective
/// conditions"). Per quantity the most local source wins:
/// <list type="bullet">
/// <item>Temperature and humidity: a sensor placed where riders are (inside a hall, outside at an outdoor track); else
/// outdoors the MET forecast and indoors the hall's typical values; else unknown. A sensor without humidity takes the
/// humidity the facility would otherwise use.</item>
/// <item>Pressure: a sensor placed where riders are, then a sensor placed on the other side of the wall (pressure is
/// the same in and out), then MET's sea-level pressure brought up to the facility's elevation.</item>
/// </list>
/// </summary>
public static class EffectiveConditions
{
    /// <summary>A MET reading older than this is not shown.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromHours(MaximumAgeHours);
    private const double MaximumAgeHours = 3;

    /// <summary>
    /// A MET forecast reading counts for its hour only when it was fetched or confirmed at most
    /// <see cref="MaximumAge"/> before the hour began. Each fetch stores 48 hours ahead, so after a fetch outage the
    /// passed hours keep guesses up to two days old: every read of past hours (the hours Statistics copies, the
    /// 30-day mean, the admin history) leaves those out. Station observations are measured and need no such limit.
    /// </summary>
    public static readonly Expression<Func<ConditionsReading, bool>> ForecastCounts =
        reading => reading.FetchedAt >= reading.Time.AddHours(-MaximumAgeHours);

    private static readonly Func<ConditionsReading, bool> forecastCounts = ForecastCounts.Compile();

    /// <summary><see cref="ForecastCounts"/> for a reading already loaded.</summary>
    public static bool ForecastCountsFor(ConditionsReading reading) => forecastCounts(reading);

    /// <summary>A sensor whose latest reading is older than this is not used: the next source takes over.</summary>
    public static readonly TimeSpan SensorMaximumAge = TimeSpan.FromMinutes(15);
    /// <summary>The window of the mean density.</summary>
    public static readonly TimeSpan MeanWindow = TimeSpan.FromDays(30);
    /// <summary>Hours of readings the mean needs before it is shown.</summary>
    public const int MeanMinimumReadings = 24;
    /// <summary>Hall humidity assumed when an admin gave a temperature but no humidity; humidity moves density little.</summary>
    public const double DefaultIndoorRelativeHumidity = 0.5;

    /// <summary>The conditions now from MET alone (no sensor).</summary>
    public static FacilityConditionsDTO? Compute(ConditionsFacility facility, ConditionsReading? latest,
        ConditionsWindow? window, DateTimeOffset now) =>
        Compute(facility, latest, [], window, null, now);

    /// <summary>
    /// The conditions now from the latest MET reading, each sensor's latest reading and the sums of the last 30 days;
    /// null when the facility shows none, or no source is recent enough.
    /// </summary>
    public static FacilityConditionsDTO? Compute(ConditionsFacility facility, ConditionsReading? latest,
        IReadOnlyCollection<SensorConditions> sensors, ConditionsWindow? window,
        IReadOnlyDictionary<Guid, SensorWindow>? sensorWindows, DateTimeOffset now) =>
        facility.ConditionsOff ? null : Combine(facility, latest, sensors, window, sensorWindows, now);

    private static FacilityConditionsDTO? Combine(ConditionsFacility facility, ConditionsReading? latest,
        IReadOnlyCollection<SensorConditions> sensors, ConditionsWindow? window,
        IReadOnlyDictionary<Guid, SensorWindow>? sensorWindows, DateTimeOffset now)
    {
        var met = latest is not null && now - latest.FetchedAt <= MaximumAge ? latest : null;
        var recent = sensors.Where(sensor => now - sensor.Time <= SensorMaximumAge).ToList();
        if (met is null && recent.Count == 0) return null;

        var air = Air(facility, met, recent);
        var pressure = Pressure(facility, met, recent);
        double? density = pressure.Value is { } p && air.Temperature is { } t && air.Humidity is { } h ? AirDensity.Of(p, t, h) : null;
        var used = new[] { air.Sensor, pressure.Sensor }.OfType<SensorConditions>().ToList();
        var updated = used.Select(sensor => sensor.Time).Append(met?.FetchedAt ?? DateTimeOffset.MinValue).Max();
        return new FacilityConditionsDTO
        {
            FacilityId = facility.Id,
            Environment = facility.Environment,
            Time = used.Count > 0 ? used.Max(sensor => sensor.Time) : met!.Time,
            UpdatedAt = updated,
            Pressure = pressure.Value,
            PressureSource = pressure.Source,
            PressureSeaLevel = met?.PressureSeaLevel,
            Temperature = air.Temperature,
            RelativeHumidity = air.Humidity,
            TemperatureSource = air.Source,
            OutsideTemperature = met?.Temperature,
            OutsideRelativeHumidity = met?.RelativeHumidity,
            WindSpeed = met?.WindSpeed,
            WindFromDirection = met?.WindFromDirection,
            AirDensity = density,
            AirDensityEstimated = density is not null && air.Estimated,
            AirDensityMean = density is null ? null : Mean(air, pressure, window, sensorWindows),
            Attribution = met is null ? null : ConditionsAttributionDTO.MetNorway,
        };
    }

    /// <summary>
    /// The conditions riders met during <paramref name="hour"/>, from that hour's MET reading and each sensor's mean over
    /// the hour, with the facility's settings today: the rule of <see cref="Compute(ConditionsFacility, ConditionsReading?, IReadOnlyCollection{SensorConditions}, ConditionsWindow?, IReadOnlyDictionary{Guid, SensorWindow}?, DateTimeOffset)"/>
    /// evaluated at the start of the hour, without the mean. A MET forecast counts when it was fetched or confirmed at most
    /// <see cref="MaximumAge"/> before the hour began. Null when no source covers the hour.
    /// </summary>
    public static FacilityConditionsHourDTO? Hour(ConditionsFacility facility, DateTimeOffset hour, ConditionsReading? met,
        IReadOnlyCollection<SensorConditions> sensors)
    {
        if (facility.ConditionsOff || Past(facility, hour, met, sensors) is not { } conditions) return null;
        return new FacilityConditionsHourDTO
        {
            FacilityId = facility.Id,
            Time = hour,
            Environment = facility.Environment,
            Pressure = conditions.Pressure,
            Temperature = conditions.Temperature,
            RelativeHumidity = conditions.RelativeHumidity,
            TemperatureSource = conditions.TemperatureSource,
            OutsideTemperature = conditions.OutsideTemperature,
            OutsideRelativeHumidity = conditions.OutsideRelativeHumidity,
            AirDensity = conditions.AirDensity,
            AirDensityEstimated = conditions.AirDensityEstimated,
        };
    }

    /// <summary>
    /// As <see cref="Hour"/>, with every value (pressure source, sea-level pressure, wind) and also for a facility whose
    /// conditions are switched off: its admins still see what has been stored.
    /// </summary>
    public static FacilityConditionsDTO? Past(ConditionsFacility facility, DateTimeOffset hour, ConditionsReading? met,
        IReadOnlyCollection<SensorConditions> sensors)
    {
        var atHour = sensors.Select(sensor => new SensorConditions
        {
            SourceId = sensor.SourceId, Placement = sensor.Placement, Time = hour, Temperature = sensor.Temperature,
            RelativeHumidity = sensor.RelativeHumidity, Pressure = sensor.Pressure,
        }).ToList();
        return Combine(facility, met, atHour, null, null, hour);
    }

    /// <summary>
    /// The mean density over the window, from at least a day of readings, worked out from the same sources as the
    /// density now. With MET alone outdoors it is the mean of the stored densities. Otherwise it is the density of the
    /// mean pressure, temperature and humidity of those sources (exact indoors with typical values, where density is
    /// linear in pressure; within about 0.1 % otherwise).
    /// </summary>
    private static double? Mean(AirChoice air, PressureChoice pressure, ConditionsWindow? window,
        IReadOnlyDictionary<Guid, SensorWindow>? sensorWindows)
    {
        var metWindow = window is { Count: >= MeanMinimumReadings } ? window : null;
        SensorWindow? Of(SensorConditions? sensor) =>
            sensor is not null && sensorWindows?.GetValueOrDefault(sensor.SourceId) is { Hours: >= MeanMinimumReadings } found ? found : null;

        if (air.Source == ConditionsSourceKind.MetForecast && pressure.Source == ConditionsSourceKind.MetForecast)
            return metWindow?.MeanOutdoorDensity;

        double? meanPressure = pressure.Source switch
        {
            ConditionsSourceKind.FacilitySensor => Of(pressure.Sensor)?.MeanPressure,
            ConditionsSourceKind.MetForecast => metWindow?.MeanPressure,
            _ => null,
        };
        var (meanTemperature, meanHumidity) = air.Source switch
        {
            ConditionsSourceKind.FacilitySensor when Of(air.Sensor) is { } sensor =>
                (sensor.MeanTemperature, air.Sensor!.RelativeHumidity is null ? air.Humidity : sensor.MeanRelativeHumidity),
            ConditionsSourceKind.Typical => (air.Temperature, air.Humidity),
            ConditionsSourceKind.MetForecast => (metWindow?.MeanTemperature, metWindow?.MeanRelativeHumidity),
            _ => ((double?)null, (double?)null),
        };
        return meanPressure is { } p && meanTemperature is { } t && meanHumidity is { } h ? AirDensity.Of(p, t, h) : null;
    }

    /// <summary>
    /// One forecast hour from MET and the facility's settings alone (no sensor: a sensor has no forecast). Indoors the
    /// hall's typical values stand in for the hours ahead, as they do for the hours past.
    /// </summary>
    public static FacilityConditionsForecastHourDTO Forecast(ConditionsFacility facility, ConditionsReading reading)
    {
        var air = Air(facility, reading, []);
        var pressure = StationPressure(facility, reading);
        double? density = pressure is { } p && air.Temperature is { } t && air.Humidity is { } h ? AirDensity.Of(p, t, h) : null;
        return new FacilityConditionsForecastHourDTO
        {
            Time = reading.Time,
            Pressure = pressure,
            Temperature = air.Temperature,
            RelativeHumidity = air.Humidity,
            TemperatureSource = air.Source,
            OutsideTemperature = reading.Temperature,
            OutsideRelativeHumidity = reading.RelativeHumidity,
            WindSpeed = reading.WindSpeed,
            WindFromDirection = reading.WindFromDirection,
            AirDensity = density,
            AirDensityEstimated = density is not null && air.Estimated,
        };
    }

    /// <summary>The pressure at the track: the sea-level pressure brought up the outside air column to the elevation.</summary>
    public static double? StationPressure(ConditionsFacility facility, ConditionsReading reading) =>
        facility.Elevation is { } elevation && reading is { PressureSeaLevel: { } seaLevel, Temperature: { } temperature }
            ? AirDensity.StationPressure(seaLevel, elevation, temperature) : null;

    /// <param name="Estimated">The temperature or humidity is a typical or assumed hall value, not a measurement.</param>
    private sealed record AirChoice(double? Temperature, double? Humidity, ConditionsSourceKind? Source, SensorConditions? Sensor,
        bool Estimated = false);

    private sealed record PressureChoice(double? Value, ConditionsSourceKind? Source, SensorConditions? Sensor);

    private static AirChoice Air(ConditionsFacility facility, ConditionsReading? met, IReadOnlyCollection<SensorConditions> sensors)
    {
        var outdoor = facility.Environment == ConditionsEnvironment.Outdoor;
        double? fallbackHumidity = outdoor
            ? met?.RelativeHumidity
            : facility.IndoorRelativeHumidity ?? DefaultIndoorRelativeHumidity;
        var sensor = sensors.Where(candidate => candidate.Placement == facility.Environment && candidate.Temperature is not null)
            .MaxBy(candidate => candidate.Time);
        if (sensor is not null)
            // Indoors a missing sensor humidity is the typical or default hall value; outdoors it is MET's.
            return new AirChoice(sensor.Temperature, sensor.RelativeHumidity ?? fallbackHumidity, ConditionsSourceKind.FacilitySensor, sensor,
                Estimated: sensor.RelativeHumidity is null && !outdoor);
        if (outdoor)
            return met is null
                ? new AirChoice(null, null, null, null)
                : new AirChoice(met.Temperature, met.RelativeHumidity, ConditionsSourceKind.MetForecast, null);
        return facility.IndoorTemperature is { } indoor
            ? new AirChoice(indoor, fallbackHumidity, ConditionsSourceKind.Typical, null, Estimated: true)
            : new AirChoice(null, null, null, null);
    }

    private static PressureChoice Pressure(ConditionsFacility facility, ConditionsReading? met, IReadOnlyCollection<SensorConditions> sensors)
    {
        var sensor = sensors.Where(candidate => candidate.Pressure is not null)
            .OrderByDescending(candidate => candidate.Placement == facility.Environment)
            .ThenByDescending(candidate => candidate.Time)
            .FirstOrDefault();
        if (sensor is not null) return new PressureChoice(sensor.Pressure, ConditionsSourceKind.FacilitySensor, sensor);
        return met is not null && StationPressure(facility, met) is { } station
            ? new PressureChoice(station, ConditionsSourceKind.MetForecast, null)
            : new PressureChoice(null, null, null);
    }
}

/// <summary>A facility sensor's latest reading (or, for an hour in the past, its mean over the hour).</summary>
public sealed class SensorConditions
{
    public Guid SourceId { get; set; }
    public ConditionsEnvironment Placement { get; set; }
    public DateTimeOffset Time { get; set; }
    public double? Temperature { get; set; }
    public double? RelativeHumidity { get; set; }
    public double? Pressure { get; set; }
}

/// <summary>A facility sensor's readings of the last 30 days, summed: the hours it covered and its mean values.</summary>
public sealed class SensorWindow
{
    public Guid SourceId { get; set; }
    public int Hours { get; set; }
    public double? MeanTemperature { get; set; }
    public double? MeanRelativeHumidity { get; set; }
    public double? MeanPressure { get; set; }
}

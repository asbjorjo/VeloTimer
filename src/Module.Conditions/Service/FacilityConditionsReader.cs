using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Model;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Service;

/// <summary>Current conditions for facilities, from the stored MET and sensor readings and the facilities' settings.</summary>
public sealed class FacilityConditionsReader(ConditionsDbContext storage, ConditionsFacilities facilities, TimeProvider clock)
{
    /// <summary>The conditions now at each facility that shows them and has a recent reading; others are left out.</summary>
    public async Task<IReadOnlyList<FacilityConditionsDTO>> CurrentAsync(IReadOnlyCollection<Guid> facilityIds,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var settings = (await facilities.GetAsync(cancellationToken))
            .Where(facility => facilityIds.Contains(facility.Id) && !facility.ConditionsOff)
            .ToDictionary(facility => facility.Id);
        if (settings.Count == 0) return [];
        var ids = settings.Keys.ToList();
        var forecasts = storage.Readings.AsNoTracking().Where(reading => ids.Contains(reading.FacilityId)
            && storage.Sources.Any(source => source.Id == reading.SourceId && source.Kind == ConditionsSourceKind.MetForecast));

        // The hour now: the newest timestep at or before now, or the first one within the hour ahead (a new facility
        // fetched just before the hour turns). Hours further ahead are stored for later, not shown.
        var soon = now.AddHours(1);
        var candidates = await forecasts.Where(reading => reading.Time > now.AddHours(-EffectiveConditions.MaximumAge.TotalHours - 1)
                && reading.Time <= soon)
            .ToListAsync(cancellationToken);
        var latest = candidates.GroupBy(reading => reading.FacilityId).ToDictionary(group => group.Key,
            group => group.Where(reading => reading.Time <= now).MaxBy(reading => reading.Time) ?? group.MinBy(reading => reading.Time)!);
        var sensors = await LatestSensorsAsync(ids, now, cancellationToken);
        if (latest.Count == 0 && sensors.Count == 0) return [];

        // The 30-day mean is summed in the database, not read row by row (about 720 rows a facility).
        var from = now - EffectiveConditions.MeanWindow;
        var withLatest = latest.Keys.ToList();
        var means = await forecasts.Where(reading => withLatest.Contains(reading.FacilityId) && reading.Time >= from
                && reading.Time <= now && reading.Pressure != null)
            .Where(EffectiveConditions.ForecastCounts)
            .GroupBy(reading => reading.FacilityId)
            .Select(group => new ConditionsWindow
            {
                FacilityId = group.Key,
                Count = group.Count(),
                MeanPressure = group.Average(reading => reading.Pressure!.Value),
                MeanOutdoorDensity = group.Average(reading => reading.AirDensity),
                MeanTemperature = group.Average(reading => reading.Temperature),
                MeanRelativeHumidity = group.Average(reading => reading.RelativeHumidity),
            })
            .ToDictionaryAsync(window => window.FacilityId, cancellationToken);
        var sensorWindows = await SensorWindowsAsync(sensors.SelectMany(group => group.Value).Select(sensor => sensor.SourceId).ToList(),
            from, now, cancellationToken);

        var result = new List<FacilityConditionsDTO>();
        foreach (var facilityId in ids)
        {
            var reading = latest.GetValueOrDefault(facilityId);
            var facilitySensors = sensors.GetValueOrDefault(facilityId) ?? [];
            if (reading is null && facilitySensors.Count == 0) continue;
            if (EffectiveConditions.Compute(settings[facilityId], reading, facilitySensors, means.GetValueOrDefault(facilityId),
                    sensorWindows, now) is { } conditions)
                result.Add(conditions);
        }
        return result;
    }

    /// <summary>
    /// MET's forecast for the hours after the current one, up to <see cref="ConditionsRoutes.ForecastHorizon"/>, from a
    /// fetch at most <see cref="EffectiveConditions.MaximumAge"/> old. Null when the facility shows no conditions or has no
    /// such forecast. A hall without typical values holds its latest indoor sensor reading steady over the hours ahead.
    /// </summary>
    public async Task<FacilityConditionsForecastDTO?> ForecastAsync(Guid facilityId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if ((await facilities.GetAsync(cancellationToken)).FirstOrDefault(facility => facility.Id == facilityId) is not { ConditionsOff: false } facility)
            return null;
        var fresh = now - EffectiveConditions.MaximumAge;
        var until = now + ConditionsRoutes.ForecastHorizon;
        var readings = await storage.Readings.AsNoTracking()
            .Where(reading => reading.FacilityId == facilityId && reading.Time > now && reading.Time <= until && reading.FetchedAt >= fresh
                && storage.Sources.Any(source => source.Id == reading.SourceId && source.Kind == ConditionsSourceKind.MetForecast))
            .OrderBy(reading => reading.Time)
            .ToListAsync(cancellationToken);
        if (readings.Count == 0) return null;

        var current = (await CurrentAsync([facilityId], cancellationToken)).FirstOrDefault();
        var settings = facility;
        if (facility.Environment == ConditionsEnvironment.Indoor && facility.IndoorTemperature is null
            && current is { TemperatureSource: ConditionsSourceKind.FacilitySensor, Temperature: { } held })
            // The hall's climate now, held steady: the forecast then marks the density estimated, as typical values are.
            settings = new ConditionsFacility
            {
                Id = facility.Id, Latitude = facility.Latitude, Longitude = facility.Longitude, Elevation = facility.Elevation,
                Environment = facility.Environment, IndoorTemperature = held,
                IndoorRelativeHumidity = current.RelativeHumidity ?? facility.IndoorRelativeHumidity, TimeZone = facility.TimeZone,
            };
        return new FacilityConditionsForecastDTO
        {
            FacilityId = facilityId,
            Environment = facility.Environment,
            UpdatedAt = readings.Max(reading => reading.FetchedAt),
            AirDensityMean = current?.AirDensityMean,
            Hours = readings.Select(reading => EffectiveConditions.Forecast(settings, reading)).ToList(),
        };
    }

    /// <summary>
    /// The effective conditions of every hour in [<paramref name="from"/>, <paramref name="to"/>) that has started, for
    /// every facility that shows conditions, ordered by facility and hour: the hour's MET forecast and each facility
    /// sensor's mean over the hour. Hours ahead are forecasts that later fetches overwrite, so they are left out until
    /// they begin.
    /// </summary>
    public async Task<IReadOnlyList<FacilityConditionsHourDTO>> HoursAsync(DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (to > now) to = now;
        if (from >= to) return [];
        var settings = (await facilities.GetAsync(cancellationToken)).Where(facility => !facility.ConditionsOff)
            .ToDictionary(facility => facility.Id);
        if (settings.Count == 0) return [];
        var ids = settings.Keys.ToList();
        // A forecast counts for an hour only when it was fetched or confirmed at most MaximumAge before the hour began,
        // as for the conditions now: during a fetch outage the hours stored ahead stay in, older guesses do not. Station
        // observations (Frost) are measured, so they need no such limit and win over the forecast for their hour.
        // Same rule as EffectiveConditions.ForecastCounts, written out for the join.
        var maximumAge = EffectiveConditions.MaximumAge.TotalHours;
        var met = (await (
                from reading in storage.Readings.AsNoTracking()
                join source in storage.Sources.AsNoTracking() on reading.SourceId equals source.Id
                where ids.Contains(reading.FacilityId) && reading.Time >= @from && reading.Time < to
                    && (source.Kind == ConditionsSourceKind.MetObservation
                        || (source.Kind == ConditionsSourceKind.MetForecast && reading.FetchedAt >= reading.Time.AddHours(-maximumAge)))
                select new { Reading = reading, source.Kind })
                .ToListAsync(cancellationToken))
            .GroupBy(row => row.Reading.FacilityId)
            .SelectMany(facility => FacilityConditionsHistory.Prefer(
                facility.Select(row => (row.Reading, row.Kind == ConditionsSourceKind.MetObservation))))
            .ToDictionary(row => (row.Reading.FacilityId, row.Reading.Time));
        var sensors = (await SensorHoursAsync(ids, from, to, cancellationToken))
            .ToLookup(sensor => (sensor.FacilityId, sensor.Hour));

        var hours = met.Keys.Concat(sensors.Select(group => group.Key)).Distinct()
            .OrderBy(key => key.FacilityId).ThenBy(key => key.Item2);
        var result = new List<FacilityConditionsHourDTO>();
        foreach (var (facilityId, hour) in hours)
        {
            var hourSensors = sensors[(facilityId, hour)].Select(sensor => new SensorConditions
            {
                SourceId = sensor.SourceId,
                Placement = Enum.TryParse<ConditionsEnvironment>(sensor.Placement, out var placement) ? placement : ConditionsEnvironment.Indoor,
                Time = hour,
                Temperature = sensor.Temperature,
                RelativeHumidity = sensor.RelativeHumidity,
                Pressure = sensor.Pressure,
            }).ToList();
            var reading = met.GetValueOrDefault((facilityId, hour));
            if (EffectiveConditions.Hour(settings[facilityId], hour, reading.Reading, hourSensors) is not { } conditions) continue;
            // Compute names MET's values MetForecast; an observed hour came from the station.
            if (reading.Observed && conditions.TemperatureSource == ConditionsSourceKind.MetForecast)
                conditions.TemperatureSource = ConditionsSourceKind.MetObservation;
            result.Add(conditions);
        }
        return result;
    }

    /// <summary>Each facility sensor's mean per hour (per-minute rows and rolled-up hourly means alike), summed in the database.</summary>
    private async Task<List<SensorHour>> SensorHoursAsync(List<Guid> facilityIds, DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var ids = facilityIds.ToArray();
        var kind = nameof(ConditionsSourceKind.FacilitySensor);
        return await storage.Database.SqlQuery<SensorHour>($"""
                SELECT reading.facility_id AS facility_id,
                    reading.source_id AS source_id,
                    source.placement AS placement,
                    date_trunc('hour', reading.time, 'UTC') AS hour,
                    avg(reading.temperature) AS temperature,
                    avg(reading.relative_humidity) AS relative_humidity,
                    avg(reading.pressure) AS pressure
                FROM conditions.reading reading
                JOIN conditions.source source ON source.id = reading.source_id
                WHERE source.kind = {kind} AND reading.facility_id = ANY({ids}) AND reading.time >= {from} AND reading.time < {to}
                GROUP BY reading.facility_id, reading.source_id, source.placement, date_trunc('hour', reading.time, 'UTC')
                """)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Each facility sensor's newest reading of the last <see cref="EffectiveConditions.SensorMaximumAge"/>.</summary>
    private async Task<Dictionary<Guid, List<SensorConditions>>> LatestSensorsAsync(List<Guid> facilityIds, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var since = now - EffectiveConditions.SensorMaximumAge;
        // A sensor clock a little ahead is still read; Timing drops readings over 5 minutes ahead.
        var until = now.AddMinutes(5);
        var recent = await (
                from reading in storage.Readings.AsNoTracking()
                join source in storage.Sources.AsNoTracking() on reading.SourceId equals source.Id
                where source.Kind == ConditionsSourceKind.FacilitySensor && facilityIds.Contains(reading.FacilityId)
                    && reading.Time >= since && reading.Time <= until && !reading.RolledUp
                select new { reading.FacilityId, reading.SourceId, source.Placement, reading.Time, reading.Temperature,
                    reading.RelativeHumidity, reading.Pressure })
            .ToListAsync(cancellationToken);
        return recent.GroupBy(reading => reading.SourceId)
            .Select(group => group.MaxBy(reading => reading.Time)!)
            .GroupBy(reading => reading.FacilityId)
            .ToDictionary(group => group.Key, group => group.Select(reading => new SensorConditions
            {
                SourceId = reading.SourceId,
                Placement = reading.Placement ?? ConditionsEnvironment.Indoor,
                // Counted as now when slightly ahead, so its age is never negative.
                Time = reading.Time > now ? now : reading.Time,
                Temperature = reading.Temperature,
                RelativeHumidity = reading.RelativeHumidity,
                Pressure = reading.Pressure,
            }).ToList());
    }

    /// <summary>The sensors' means over the window and how many hours they cover, summed in the database.</summary>
    private async Task<Dictionary<Guid, SensorWindow>> SensorWindowsAsync(List<Guid> sourceIds, DateTimeOffset from, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (sourceIds.Count == 0) return [];
        var ids = sourceIds.Distinct().ToArray();
        return await storage.Database.SqlQuery<SensorWindow>($"""
                SELECT source_id AS source_id,
                    count(DISTINCT date_trunc('hour', time, 'UTC'))::int AS hours,
                    avg(temperature) AS mean_temperature,
                    avg(relative_humidity) AS mean_relative_humidity,
                    avg(pressure) AS mean_pressure
                FROM conditions.reading
                WHERE source_id = ANY({ids}) AND time >= {from} AND time <= {now}
                GROUP BY source_id
                """)
            .ToDictionaryAsync(window => window.SourceId, cancellationToken);
    }
}

/// <summary>A facility's stored readings of the last 30 days, summed: station pressure and the outdoor density.</summary>
public sealed class ConditionsWindow
{
    public Guid FacilityId { get; set; }
    public int Count { get; set; }
    public double MeanPressure { get; set; }
    public double? MeanOutdoorDensity { get; set; }
    public double? MeanTemperature { get; set; }
    public double? MeanRelativeHumidity { get; set; }
}

/// <summary>A facility sensor's mean over one hour.</summary>
public sealed class SensorHour
{
    public Guid FacilityId { get; set; }
    public Guid SourceId { get; set; }
    public string? Placement { get; set; }
    public DateTimeOffset Hour { get; set; }
    public double? Temperature { get; set; }
    public double? RelativeHumidity { get; set; }
    public double? Pressure { get; set; }
}

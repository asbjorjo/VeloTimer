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

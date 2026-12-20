using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Model;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Service;

/// <summary>
/// A facility's conditions over time and its sources' state (docs/atmospheric-conditions-plan.md, phase 2). Each stored
/// hour is worked out like the conditions now (<see cref="EffectiveConditions"/>), with the facility's current settings;
/// hours ahead are never shown.
/// </summary>
public sealed class FacilityConditionsHistory(ConditionsDbContext storage, ConditionsFacilities facilities, TimeProvider clock)
{
    /// <summary>A facility's settings, or null when Facilities does not know it.</summary>
    public async Task<ConditionsFacility?> FacilityAsync(Guid facilityId, CancellationToken cancellationToken) =>
        (await facilities.GetAsync(cancellationToken)).FirstOrDefault(facility => facility.Id == facilityId);

    /// <summary>
    /// The points from <paramref name="from"/> (inclusive) to <paramref name="to"/> (exclusive), capped at now. The
    /// caller validates the range.
    /// </summary>
    public async Task<FacilityConditionsHistoryDTO> ReadAsync(ConditionsFacility facility, ConditionsBucket bucket,
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var until = to < now ? to : now;
        var readings = await storage.Readings.AsNoTracking()
            .Where(reading => reading.FacilityId == facility.Id && reading.Time >= from && reading.Time < until
                && storage.Sources.Any(source => source.Id == reading.SourceId && source.Kind == ConditionsSourceKind.MetForecast))
            .OrderBy(reading => reading.Time)
            .ToListAsync(cancellationToken);
        var zone = Zone(facility.TimeZone);
        var points = bucket == ConditionsBucket.Hour
            ? readings.Select(reading => Point(facility, reading.Time, [reading])).ToList()
            : readings.GroupBy(reading => DayStart(reading.Time, zone))
                .Select(day => Point(facility, day.Key, day.ToList())).ToList();
        return new FacilityConditionsHistoryDTO
        {
            FacilityId = facility.Id,
            Environment = facility.Environment,
            Bucket = bucket == ConditionsBucket.Hour ? "hour" : "day",
            TimeZone = zone.Id,
            From = from,
            To = to,
            AirDensityEstimated = facility.Environment == ConditionsEnvironment.Indoor && facility.IndoorTemperature is not null,
            Points = points,
        };
    }

    /// <summary>The facility's settings and each source's fetch state and stored hours.</summary>
    public async Task<FacilityConditionsStatusDTO> StatusAsync(ConditionsFacility facility, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var sources = await storage.Sources.AsNoTracking().Where(source => source.FacilityId == facility.Id)
            .OrderBy(source => source.Kind).ToListAsync(cancellationToken);
        var ids = sources.Select(source => source.Id).ToList();
        var counts = await storage.Readings.AsNoTracking()
            .Where(reading => ids.Contains(reading.SourceId) && reading.Time <= now)
            .GroupBy(reading => reading.SourceId)
            .Select(group => new { SourceId = group.Key, Count = group.Count(), First = group.Min(r => r.Time), Last = group.Max(r => r.Time) })
            .ToDictionaryAsync(row => row.SourceId, cancellationToken);
        return new FacilityConditionsStatusDTO
        {
            FacilityId = facility.Id,
            Enabled = !facility.ConditionsOff,
            HasLocation = facility.HasLocation,
            Elevation = facility.Elevation,
            Environment = facility.Environment,
            IndoorTemperature = facility.IndoorTemperature,
            IndoorRelativeHumidity = facility.IndoorRelativeHumidity,
            Sources = sources.Select(source => new ConditionsSourceStatusDTO
            {
                Id = source.Id,
                Kind = source.Kind,
                LastFetchedAt = source.LastFetchedAt,
                NextFetchAt = source.NextFetchAt,
                LastError = source.LastError,
                Readings = counts.TryGetValue(source.Id, out var count) ? count.Count : 0,
                FirstReading = counts.TryGetValue(source.Id, out var first) ? first.First : null,
                LastReading = counts.TryGetValue(source.Id, out var last) ? last.Last : null,
            }).ToList(),
        };
    }

    /// <summary>The facility's zone, or UTC when the id is unknown on this host.</summary>
    public static TimeZoneInfo Zone(string id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;

    /// <summary>The UTC instant of local midnight of the day <paramref name="time"/> falls on in <paramref name="zone"/>.</summary>
    public static DateTimeOffset DayStart(DateTimeOffset time, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(time, zone);
        var midnight = local.Date;
        // Midnight may not exist (a DST gap at 00:00 in a few zones): take the first valid instant after it.
        while (zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(30);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    private static ConditionsPointDTO Point(ConditionsFacility facility, DateTimeOffset time, IReadOnlyList<ConditionsReading> hours)
    {
        var pressures = hours.Select(hour => EffectiveConditions.StationPressure(facility, hour)).ToList();
        var temperatures = hours.Select(hour => facility.Environment == ConditionsEnvironment.Outdoor
            ? hour.Temperature : facility.IndoorTemperature).ToList();
        var densities = hours.Select(hour => EffectiveConditions.Density(facility, hour)).ToList();
        var winds = hours.Where(hour => hour.WindSpeed is not null).Select(hour => hour.WindSpeed!.Value).ToList();
        return new ConditionsPointDTO
        {
            Time = time,
            Hours = hours.Count,
            Pressure = Mean(pressures),
            PressureSeaLevel = hours.Average(hour => hour.PressureSeaLevel),
            Temperature = Mean(temperatures),
            OutsideTemperature = hours.Average(hour => hour.Temperature),
            OutsideRelativeHumidity = hours.Average(hour => hour.RelativeHumidity),
            WindSpeed = winds.Count == 0 ? null : winds.Average(),
            AirDensity = Mean(densities),
        };
    }

    /// <summary>The mean when every hour has a value; null when any is unknown (they share the same settings).</summary>
    private static double? Mean(IReadOnlyList<double?> values) =>
        values.Count == 0 || values.Any(value => value is null) ? null : values.Average(value => value!.Value);
}

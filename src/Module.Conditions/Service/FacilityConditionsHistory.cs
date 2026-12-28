using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VeloTime.Module.Conditions.Frost;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Model;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Service;

/// <summary>
/// A facility's conditions over time and its sources' state (docs/atmospheric-conditions-plan.md, phase 2). Each stored
/// hour is worked out like the conditions now (<see cref="EffectiveConditions"/>), from each facility sensor's mean over
/// the hour, the hour's MET reading and the facility's current settings; hours ahead are never shown. An hour with a
/// station observation uses it as its MET reading; the forecast fills the other hours.
/// </summary>
public sealed class FacilityConditionsHistory(ConditionsDbContext storage, ConditionsFacilities facilities, TimeProvider clock,
    IOptions<FrostOptions> frost)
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
        var rows = await storage.Readings.AsNoTracking()
            .Where(reading => reading.FacilityId == facility.Id && reading.Time >= from && reading.Time < until)
            .Join(storage.Sources.Where(source => source.Kind == ConditionsSourceKind.MetForecast || source.Kind == ConditionsSourceKind.MetObservation),
                reading => reading.SourceId, source => source.Id, (reading, source) => new { Reading = reading, source.Kind })
            .ToListAsync(cancellationToken);
        // Forecast guesses left over from a fetch outage are not history (EffectiveConditions.ForecastCounts).
        var readings = Prefer(rows.Where(row => row.Kind == ConditionsSourceKind.MetObservation || EffectiveConditions.ForecastCountsFor(row.Reading))
            .Select(row => (row.Reading, row.Kind == ConditionsSourceKind.MetObservation)))
            .ToDictionary(hour => hour.Reading.Time);
        var sensors = await SensorHours.ReadAsync(storage, [facility.Id], from, until, cancellationToken);
        var hours = new List<PastHour>();
        // A range that starts within an hour leaves that hour out for every source.
        foreach (var time in readings.Keys.Concat(sensors.Select(group => group.Key.Hour)).Where(time => time >= from).Distinct().Order())
        {
            var met = readings.GetValueOrDefault(time);
            if (EffectiveConditions.Past(facility, time, met.Reading, sensors[(facility.Id, time)].ToList()) is { } conditions)
                hours.Add(new PastHour(time, conditions, met.Observed));
        }
        var zone = Zone(facility.TimeZone);
        var points = bucket == ConditionsBucket.Hour
            ? hours.Select(hour => Point(hour.Time, [hour])).ToList()
            : hours.GroupBy(hour => DayStart(hour.Time, zone)).Select(day => Point(day.Key, day.ToList())).ToList();
        return new FacilityConditionsHistoryDTO
        {
            FacilityId = facility.Id,
            Environment = facility.Environment,
            Bucket = bucket == ConditionsBucket.Hour ? "hour" : "day",
            TimeZone = zone.Id,
            From = from,
            To = to,
            AirDensityEstimated = hours.Any(hour => hour.Conditions.AirDensityEstimated),
            Points = points,
        };
    }

    /// <summary>The facility's settings and each source's fetch state and stored hours.</summary>
    public async Task<FacilityConditionsStatusDTO> StatusAsync(ConditionsFacility facility, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var sources = await storage.Sources.AsNoTracking().Where(source => source.FacilityId == facility.Id)
            .OrderBy(source => source.Kind).ToListAsync(cancellationToken);
        var ids = sources.Select(source => source.Id).ToArray();
        // Distinct hours: a sensor's readings are a minute apart until they are rolled up.
        var counts = await storage.Database.SqlQuery<StoredHours>($"""
                SELECT source_id AS source_id,
                    count(DISTINCT date_trunc('hour', time, 'UTC'))::int AS count,
                    min(time) AS first,
                    max(time) AS last
                FROM conditions.reading
                WHERE source_id = ANY({ids}) AND time <= {now}
                GROUP BY source_id
                """)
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
                Station = source.Station,
                StationName = source.StationName,
                StationDistance = source.StationDistance,
                StationElevation = source.StationElevation,
                FetchedUntil = source.Cursor,
            }).ToList(),
            ObservationsAvailable = FrostFetcher.Configured(frost.Value) && facility.HasLocation && !facility.ConditionsOff,
        };
    }

    /// <summary>One reading per hour, in time order: the observation where there is one, else the forecast.</summary>
    public static List<(ConditionsReading Reading, bool Observed)> Prefer(IEnumerable<(ConditionsReading Reading, bool Observed)> readings) =>
        readings.GroupBy(hour => hour.Reading.Time)
            .Select(hour => hour.OrderByDescending(candidate => candidate.Observed).First())
            .OrderBy(hour => hour.Reading.Time)
            .ToList();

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

    /// <summary>The hours stored for one source, up to now.</summary>
    private sealed class StoredHours
    {
        public Guid SourceId { get; set; }
        public int Count { get; set; }
        public DateTimeOffset First { get; set; }
        public DateTimeOffset Last { get; set; }
    }

    /// <summary>One past hour: the conditions riders met, and whether its MET reading is a station observation.</summary>
    private sealed record PastHour(DateTimeOffset Time, FacilityConditionsDTO Conditions, bool Observed)
    {
        public bool Measured => Conditions.TemperatureSource == ConditionsSourceKind.FacilitySensor
            || Conditions.PressureSource == ConditionsSourceKind.FacilitySensor;
    }

    /// <summary>
    /// The mean of the hours. Each value is averaged over the hours that have it: a sensor may cover part of a day, and
    /// its hours may lack the weather.
    /// </summary>
    private static ConditionsPointDTO Point(DateTimeOffset time, IReadOnlyList<PastHour> hours) => new()
    {
        Time = time,
        Hours = hours.Count,
        Pressure = hours.Average(hour => hour.Conditions.Pressure),
        PressureSeaLevel = hours.Average(hour => hour.Conditions.PressureSeaLevel),
        Temperature = hours.Average(hour => hour.Conditions.Temperature),
        OutsideTemperature = hours.Average(hour => hour.Conditions.OutsideTemperature),
        OutsideRelativeHumidity = hours.Average(hour => hour.Conditions.OutsideRelativeHumidity),
        WindSpeed = hours.Average(hour => hour.Conditions.WindSpeed),
        AirDensity = hours.Average(hour => hour.Conditions.AirDensity),
        ObservedHours = hours.Count(hour => hour.Observed),
        SensorHours = hours.Count(hour => hour.Measured),
    };
}

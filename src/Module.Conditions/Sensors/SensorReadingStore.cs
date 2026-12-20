using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Sensors;

/// <summary>
/// A reading from a sensor at the track, as Timing forwards it (<c>FacilityAtmosphericReadingV1</c>): kelvin, fraction,
/// pascal as measured, UTC.
/// </summary>
public sealed record SensorReading(Guid FacilityId, Guid InstallationId, string SensorId, ConditionsEnvironment Placement,
    DateTimeOffset Time, double? Temperature, double? RelativeHumidity, double? Pressure);

/// <summary>
/// Stores facility sensor readings (docs/atmospheric-conditions-plan.md, phase 4). Each sensor of each installation is
/// its own <see cref="ConditionsSourceKind.FacilitySensor"/> source at the facility, created on its first reading and
/// following the placement the agent reports. A redelivered reading overwrites itself; a reading for an hour that was
/// already rolled up is dropped.
/// </summary>
public sealed class SensorReadingStore(ConditionsDbContext storage, TimeProvider clock)
{
    public static string SensorKey(Guid installationId, string sensorId) => $"{installationId}/{sensorId}";

    /// <summary>Stores the reading; returns false when it was dropped.</summary>
    public async Task<bool> StoreAsync(SensorReading reading, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var key = SensorKey(reading.InstallationId, reading.SensorId);
        var placement = reading.Placement.ToString();
        var kind = nameof(ConditionsSourceKind.FacilitySensor);
        var time = reading.Time.ToUniversalTime();
        // The density of the air the sensor measures, when it measures all three.
        double? density = reading is { Pressure: { } pressure, Temperature: { } temperature, RelativeHumidity: { } humidity }
            ? AirDensity.Of(pressure, temperature, humidity) : null;

        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var sourceId = (await storage.Database.SqlQuery<Guid>($"""
            INSERT INTO conditions.source (id, facility_id, kind, sensor_key, placement, next_fetch_at, last_fetched_at)
            VALUES ({Guid.CreateVersion7()}, {reading.FacilityId}, {kind}, {key}, {placement}, {now}, {now})
            ON CONFLICT (facility_id, kind, sensor_key) DO UPDATE
                SET placement = EXCLUDED.placement, last_fetched_at = EXCLUDED.last_fetched_at
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken)).Single();
        var stored = await storage.Database.ExecuteSqlAsync($"""
            INSERT INTO conditions.reading (source_id, facility_id, time, temperature, relative_humidity, pressure, air_density,
                fetched_at, rolled_up)
            VALUES ({sourceId}, {reading.FacilityId}, {time}, {reading.Temperature}, {reading.RelativeHumidity}, {reading.Pressure},
                {density}, {now}, false)
            ON CONFLICT (source_id, time) DO UPDATE
                SET temperature = EXCLUDED.temperature, relative_humidity = EXCLUDED.relative_humidity,
                    pressure = EXCLUDED.pressure, air_density = EXCLUDED.air_density, fetched_at = EXCLUDED.fetched_at
                WHERE NOT conditions.reading.rolled_up
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        ConditionsInstrumentation.SensorReadings.Add(1,
            new KeyValuePair<string, object?>("result", stored > 0 ? "stored" : "dropped"));
        return stored > 0;
    }
}

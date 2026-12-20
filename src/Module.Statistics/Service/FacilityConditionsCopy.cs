using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

/// <summary>One hour of a facility's effective conditions as the Conditions API reports it (SI units, UTC hour).</summary>
public sealed record FacilityConditionsHourRow(Guid FacilityId, DateTime HourStart, string Environment, double? Pressure,
    double? Temperature, double? RelativeHumidity, string? TemperatureSource, double? OutsideTemperature,
    double? OutsideRelativeHumidity, double? AirDensity, bool AirDensityEstimated);

/// <summary>
/// Keeps <c>statistics.facility_conditions_hour</c> equal to what Conditions reports (docs/atmospheric-conditions-plan.md,
/// "Analysis"). Each call replaces one time range: hours Conditions no longer lists there (a facility that switched
/// conditions off) are deleted, changed hours are updated, the rest are left alone. Idempotent, so replicas or
/// overlapping ranges may repeat it.
/// </summary>
public sealed class FacilityConditionsCopy(StatisticsDbContext storage, TimeProvider clock)
{
    /// <summary>Replaces the hours in [<paramref name="from"/>, <paramref name="to"/>) with <paramref name="hours"/>;
    /// returns the rows inserted, updated or deleted.</summary>
    public async Task<int> ReplaceAsync(DateTime from, DateTime to, IReadOnlyList<FacilityConditionsHourRow> hours,
        CancellationToken cancellationToken)
    {
        if (from.Kind != DateTimeKind.Utc || to.Kind != DateTimeKind.Utc)
            throw new ArgumentException("The range must be UTC.");
        var inRange = hours.Where(hour => hour.HourStart >= from && hour.HourStart < to)
            .DistinctBy(hour => (hour.FacilityId, hour.HourStart)).ToList();
        var now = clock.GetUtcNow().UtcDateTime;
        NpgsqlParameter[] parameters =
        [
            new("from", NpgsqlDbType.TimestampTz) { Value = from },
            new("to", NpgsqlDbType.TimestampTz) { Value = to },
            new("now", NpgsqlDbType.TimestampTz) { Value = now },
            Array("facility", NpgsqlDbType.Uuid, inRange.Select(h => h.FacilityId)),
            Array("hour", NpgsqlDbType.TimestampTz, inRange.Select(h => DateTime.SpecifyKind(h.HourStart, DateTimeKind.Utc))),
            Array("environment", NpgsqlDbType.Varchar, inRange.Select(h => h.Environment)),
            Array("pressure", NpgsqlDbType.Double, inRange.Select(h => (object?)h.Pressure)),
            Array("temperature", NpgsqlDbType.Double, inRange.Select(h => (object?)h.Temperature)),
            Array("humidity", NpgsqlDbType.Double, inRange.Select(h => (object?)h.RelativeHumidity)),
            Array("source", NpgsqlDbType.Varchar, inRange.Select(h => (object?)h.TemperatureSource)),
            Array("outside_temperature", NpgsqlDbType.Double, inRange.Select(h => (object?)h.OutsideTemperature)),
            Array("outside_humidity", NpgsqlDbType.Double, inRange.Select(h => (object?)h.OutsideRelativeHumidity)),
            Array("density", NpgsqlDbType.Double, inRange.Select(h => (object?)h.AirDensity)),
            Array("estimated", NpgsqlDbType.Boolean, inRange.Select(h => h.AirDensityEstimated)),
        ];
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        // Not composed (ToList, not Single): PostgreSQL allows data-modifying WITH only at the top level.
        var changed = (await storage.Database.SqlQueryRaw<long>(Sql, parameters).ToListAsync(cancellationToken)).Single();
        await transaction.CommitAsync(cancellationToken);
        return (int)changed;
    }

    private static NpgsqlParameter Array<T>(string name, NpgsqlDbType type, IEnumerable<T> values) =>
        new(name, NpgsqlDbType.Array | type) { Value = values.Select(value => (object?)value ?? DBNull.Value).ToArray() };

    private const string Sql = """
        WITH incoming AS (
            SELECT * FROM unnest(@facility, @hour, @environment, @pressure, @temperature, @humidity, @source,
                @outside_temperature, @outside_humidity, @density, @estimated)
                AS i(facility_id, hour_start, environment, pressure, temperature, relative_humidity, temperature_source,
                     outside_temperature, outside_relative_humidity, air_density, air_density_estimated)
        ),
        removed AS (
            DELETE FROM statistics.facility_conditions_hour h
            WHERE h.hour_start >= @from AND h.hour_start < @to
              AND NOT EXISTS (SELECT 1 FROM incoming i WHERE i.facility_id = h.facility_id AND i.hour_start = h.hour_start)
            RETURNING 1
        ),
        upserted AS (
            INSERT INTO statistics.facility_conditions_hour AS h (facility_id, hour_start, environment, pressure, temperature,
                relative_humidity, temperature_source, outside_temperature, outside_relative_humidity, air_density,
                air_density_estimated, synced_at_utc)
            SELECT facility_id, hour_start, environment, pressure, temperature, relative_humidity, temperature_source,
                outside_temperature, outside_relative_humidity, air_density, air_density_estimated, @now
            FROM incoming
            ON CONFLICT (facility_id, hour_start) DO UPDATE SET
                environment = excluded.environment, pressure = excluded.pressure, temperature = excluded.temperature,
                relative_humidity = excluded.relative_humidity, temperature_source = excluded.temperature_source,
                outside_temperature = excluded.outside_temperature,
                outside_relative_humidity = excluded.outside_relative_humidity, air_density = excluded.air_density,
                air_density_estimated = excluded.air_density_estimated, synced_at_utc = excluded.synced_at_utc
            WHERE (h.environment, h.pressure, h.temperature, h.relative_humidity, h.temperature_source,
                   h.outside_temperature, h.outside_relative_humidity, h.air_density, h.air_density_estimated)
                IS DISTINCT FROM
                  (excluded.environment, excluded.pressure, excluded.temperature, excluded.relative_humidity,
                   excluded.temperature_source, excluded.outside_temperature, excluded.outside_relative_humidity,
                   excluded.air_density, excluded.air_density_estimated)
            RETURNING 1
        )
        SELECT (SELECT count(*) FROM removed) + (SELECT count(*) FROM upserted) AS "Value";
        """;
}

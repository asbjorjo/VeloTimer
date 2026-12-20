using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Sensors;

/// <summary>
/// Keeps facility sensor readings for <see cref="RawRetention"/>, then replaces each sensor's readings of an hour with
/// their hourly mean (docs/atmospheric-conditions-plan.md, "Facility devices"). The mean takes each value over the
/// readings that have it, and the density is worked out again from the means. Safe to run on several replicas at once:
/// the work for an hour is one transaction and a second run finds nothing left.
/// </summary>
public sealed class SensorRollup(ConditionsDbContext storage, TimeProvider clock)
{
    public static readonly TimeSpan RawRetention = TimeSpan.FromDays(30);

    /// <summary>Rolls up every whole hour older than the retention; returns how many raw readings it replaced.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var cutoff = TruncateToHour(clock.GetUtcNow() - RawRetention);
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        // Raw sensor rows of the closed hours, taken out and summed in one statement; the hour's row is inserted after,
        // so an old raw reading stamped exactly on the hour never clashes with its own mean.
        var replaced = await storage.Database.ExecuteSqlAsync($"""
            CREATE TEMPORARY TABLE sensor_rollup ON COMMIT DROP AS
            WITH raw AS (
                DELETE FROM conditions.reading reading
                USING conditions.source source
                WHERE reading.source_id = source.id AND source.kind = 'FacilitySensor'
                  AND NOT reading.rolled_up AND reading.time < {cutoff}
                RETURNING reading.*
            )
            SELECT source_id, facility_id, date_trunc('hour', time, 'UTC') AS hour,
                avg(temperature) AS temperature, avg(relative_humidity) AS relative_humidity, avg(pressure) AS pressure,
                max(fetched_at) AS fetched_at, count(*) AS samples
            FROM raw
            GROUP BY source_id, facility_id, date_trunc('hour', time, 'UTC')
            """, cancellationToken);
        var samples = (await storage.Database.SqlQuery<long>($"""
            SELECT coalesce(sum(samples), 0)::bigint AS "Value" FROM sensor_rollup
            """).ToListAsync(cancellationToken)).Single();
        var hours = await storage.Database.SqlQuery<SensorHour>($"""
            SELECT source_id, facility_id, hour, temperature, relative_humidity, pressure, fetched_at
            FROM sensor_rollup
            """).ToListAsync(cancellationToken);
        foreach (var hour in hours)
        {
            double? density = hour is { Pressure: { } pressure, Temperature: { } temperature, RelativeHumidity: { } humidity }
                ? Interface.AirDensity.Of(pressure, temperature, humidity) : null;
            // A mean already stored for the hour (readings that arrived over 30 days late) keeps its value.
            await storage.Database.ExecuteSqlAsync($"""
                INSERT INTO conditions.reading (source_id, facility_id, time, temperature, relative_humidity, pressure,
                    air_density, fetched_at, rolled_up)
                VALUES ({hour.SourceId}, {hour.FacilityId}, {hour.Hour}, {hour.Temperature}, {hour.RelativeHumidity},
                    {hour.Pressure}, {density}, {hour.FetchedAt}, true)
                ON CONFLICT (source_id, time) DO NOTHING
                """, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return (int)samples;
    }

    private static DateTimeOffset TruncateToHour(DateTimeOffset time)
    {
        var utc = time.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }

    private sealed class SensorHour
    {
        public Guid SourceId { get; set; }
        public Guid FacilityId { get; set; }
        public DateTimeOffset Hour { get; set; }
        public double? Temperature { get; set; }
        public double? RelativeHumidity { get; set; }
        public double? Pressure { get; set; }
        public DateTimeOffset FetchedAt { get; set; }
    }
}

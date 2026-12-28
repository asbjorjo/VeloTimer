using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Service;

/// <summary>
/// Each facility sensor's mean per hour, per-minute rows and rolled-up hourly means alike. The hours Statistics copies
/// and the admin history both read past sensor values here, so they agree.
/// </summary>
internal static class SensorHours
{
    /// <summary>The sensor means of the readings in [<paramref name="from"/>, <paramref name="to"/>), by facility and
    /// start of the hour, summed in the database.</summary>
    public static async Task<ILookup<(Guid FacilityId, DateTimeOffset Hour), SensorConditions>> ReadAsync(ConditionsDbContext storage,
        IReadOnlyCollection<Guid> facilityIds, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var ids = facilityIds.ToArray();
        var kind = nameof(ConditionsSourceKind.FacilitySensor);
        var rows = await storage.Database.SqlQuery<SensorHour>($"""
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
        return rows.ToLookup(row => (row.FacilityId, row.Hour), row => new SensorConditions
        {
            SourceId = row.SourceId,
            Placement = Enum.TryParse<ConditionsEnvironment>(row.Placement, out var placement) ? placement : ConditionsEnvironment.Indoor,
            Time = row.Hour,
            Temperature = row.Temperature,
            RelativeHumidity = row.RelativeHumidity,
            Pressure = row.Pressure,
        });
    }

    /// <summary>A facility sensor's mean over one hour, as the query returns it.</summary>
    private sealed class SensorHour
    {
        public Guid FacilityId { get; set; }
        public Guid SourceId { get; set; }
        public string? Placement { get; set; }
        public DateTimeOffset Hour { get; set; }
        public double? Temperature { get; set; }
        public double? RelativeHumidity { get; set; }
        public double? Pressure { get; set; }
    }
}

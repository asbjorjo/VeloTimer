namespace VeloTime.Module.Statistics.Migrations;

/// <summary>
/// Copies recordings from <c>statistics.device_sample</c> (a row per second) into <c>statistics.device_recording_data</c>
/// (a row per recording), encoded as <see cref="Model.DeviceRecordingData.Set"/> does it. A recording already there is
/// replaced only when <c>device_sample</c> has more records of it, so it can run again. <c>AddDeviceRecordingData</c> runs it and leaves <c>device_sample</c> in place, because the
/// release before still reads and writes it during the rollout. The migration that drops <c>device_sample</c>, one release
/// later, runs it once more first, for files uploaded to the old pods, and records they added to a copied recording, after
/// the first copy. Do not change.
/// </summary>
internal static class DeviceRecordingDataCopyV1
{
    internal const string Sql = """
        INSERT INTO statistics.device_recording_data
            (recording_id, revision, time_start, time_deltas, distance_deltas, speed, heart_rate, power, cadence)
        SELECT recording_id, 1, min(time),
            array_agg(COALESCE(EXTRACT(EPOCH FROM time - previous_time), 0)::integer ORDER BY time),
            CASE WHEN count(centimetres) > 0 THEN array_agg(centimetres - COALESCE(previous_centimetres, 0) ORDER BY time) END,
            CASE WHEN count(millimetres_per_second) > 0 THEN array_agg(millimetres_per_second ORDER BY time) END,
            CASE WHEN count(heart_rate) > 0 THEN array_agg(heart_rate ORDER BY time) END,
            CASE WHEN count(power) > 0 THEN array_agg(power ORDER BY time) END,
            CASE WHEN count(cadence) > 0 THEN array_agg(cadence ORDER BY time) END
        FROM (
            SELECT scaled.*,
                lag(time) OVER (PARTITION BY recording_id ORDER BY time) AS previous_time,
                -- The previous record that has a distance: records without one are a partition of their own.
                lag(centimetres) OVER (PARTITION BY recording_id, centimetres IS NULL ORDER BY time) AS previous_centimetres
            FROM (
                SELECT recording_id, time, heart_rate, power, cadence,
                    CASE WHEN distance_metres >= 0 AND distance_metres <= 21474836 THEN round(distance_metres * 100)::integer END AS centimetres,
                    CASE WHEN speed >= 0 AND speed <= 2147483 THEN round(speed * 1000)::integer END AS millimetres_per_second
                FROM statistics.device_sample
            ) scaled
        ) samples
        GROUP BY recording_id
        ON CONFLICT (recording_id) DO UPDATE SET
            revision = device_recording_data.revision + 1, time_start = excluded.time_start, time_deltas = excluded.time_deltas,
            distance_deltas = excluded.distance_deltas, speed = excluded.speed, heart_rate = excluded.heart_rate,
            power = excluded.power, cadence = excluded.cadence
        WHERE cardinality(excluded.time_deltas) > cardinality(device_recording_data.time_deltas);
        """;
}

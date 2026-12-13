using Microsoft.EntityFrameworkCore;

namespace VeloTime.Module.Statistics.Storage;

/// <summary>
/// PostgreSQL upkeep of <see cref="Model.StatisticsEntryHour"/>: AFTER statement triggers on
/// <c>statistics.statistics_entry</c> fold each statement's inserted, deleted and updated rows (transition tables) into
/// per (item, facility, UTC end hour, profile) deltas, add them to the hours in the writer's transaction and delete
/// the touched hours that reach zero entries. Counters follow <see cref="StatisticsEntryTotals"/>: only valid entries
/// with a profile count, positive finite distance snapshots are summed and null or bad ones counted. Deltas commute, so
/// concurrent writers need no locks beyond the upsert's row locks, and the triggers never read the entry table.
/// The migration installs this with <see cref="InstallSql"/>; databases made with <c>EnsureCreated</c> (tests) call
/// <see cref="InstallAsync"/>.
/// </summary>
public static class StatisticsEntryHours
{
    private const string Table = "statistics.statistics_entry_hour";
    private const string PositiveFinite = "distance_metres > 0 AND distance_metres <= 1.7976931348623157e308";
    private const string Hour = "date_trunc('hour', time_end, 'UTC')";
    private const string Key = "statistics_item_key, facility_key, hour_start, stats_profile_user_id";

    private static string Aggregate(string source) => $"""
        SELECT statistics_item_key, facility_key, {Hour} AS hour_start, stats_profile_user_id,
               sum(sign)::bigint,
               coalesce(sum(sign) FILTER (WHERE distance_metres IS NULL), 0)::bigint,
               coalesce(sum(sign) FILTER (WHERE {PositiveFinite}), 0)::bigint,
               coalesce(sum(sign * distance_metres::numeric) FILTER (WHERE {PositiveFinite}), 0),
               coalesce(sum(sign) FILTER (WHERE distance_metres IS NOT NULL AND NOT ({PositiveFinite})), 0)::bigint
        FROM ({source}) AS changed
        WHERE is_valid AND stats_profile_user_id IS NOT NULL
        GROUP BY 1, 2, 3, 4
        """;

    private static string Apply(string source) => $"""
        INSERT INTO {Table} AS t ({Key}, entry_count, null_distance_count, positive_distance_count,
            positive_distance_sum, bad_distance_count)
        SELECT * FROM ({Aggregate(source)}
            ) AS delta ({Key}, entry_count, null_distance_count, positive_distance_count, positive_distance_sum,
                bad_distance_count)
        WHERE entry_count <> 0 OR null_distance_count <> 0 OR positive_distance_count <> 0
            OR positive_distance_sum <> 0 OR bad_distance_count <> 0
        ORDER BY {Key}
        ON CONFLICT ({Key}) DO UPDATE SET
            entry_count = t.entry_count + excluded.entry_count,
            null_distance_count = t.null_distance_count + excluded.null_distance_count,
            positive_distance_count = t.positive_distance_count + excluded.positive_distance_count,
            positive_distance_sum = t.positive_distance_sum + excluded.positive_distance_sum,
            bad_distance_count = t.bad_distance_count + excluded.bad_distance_count;
        -- Hours emptied by this statement (an entry moved, was invalidated or deleted). A concurrent writer that
        -- incremented the row first holds its lock; the delete then re-checks the committed count and keeps it.
        DELETE FROM {Table} t
        USING (SELECT DISTINCT statistics_item_key, facility_key, {Hour} AS hour_start, stats_profile_user_id
               FROM ({source}) AS changed
               WHERE is_valid AND stats_profile_user_id IS NOT NULL) AS touched
        WHERE t.statistics_item_key = touched.statistics_item_key AND t.facility_key = touched.facility_key
            AND t.hour_start = touched.hour_start AND t.stats_profile_user_id = touched.stats_profile_user_id
            AND t.entry_count = 0;
        """;

    private const string Columns = "statistics_item_key, facility_key, stats_profile_user_id, is_valid, time_end, distance_metres";

    /// <summary>Creates (or replaces) the trigger functions and triggers. Idempotent.</summary>
    public static readonly string InstallSql = $"""
        CREATE OR REPLACE FUNCTION statistics.statistics_entry_hours_apply() RETURNS trigger
        LANGUAGE plpgsql AS $fn$
        BEGIN
            IF TG_OP = 'INSERT' THEN
                {Apply($"SELECT {Columns}, 1 AS sign FROM new_rows")}
            ELSIF TG_OP = 'DELETE' THEN
                {Apply($"SELECT {Columns}, -1 AS sign FROM old_rows")}
            ELSE
                {Apply($"SELECT {Columns}, 1 AS sign FROM new_rows UNION ALL SELECT {Columns}, -1 AS sign FROM old_rows")}
            END IF;
            RETURN NULL;
        END
        $fn$;

        CREATE OR REPLACE FUNCTION statistics.statistics_entry_hours_truncate() RETURNS trigger
        LANGUAGE plpgsql AS $fn$
        BEGIN
            -- DELETE, not TRUNCATE: a TRUNCATE that names both tables would otherwise fail on the hours in use.
            DELETE FROM {Table};
            RETURN NULL;
        END
        $fn$;

        DROP TRIGGER IF EXISTS tr_statistics_entry_hours_insert ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_hours_update ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_hours_delete ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_hours_truncate ON statistics.statistics_entry;
        CREATE TRIGGER tr_statistics_entry_hours_insert AFTER INSERT ON statistics.statistics_entry
            REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION statistics.statistics_entry_hours_apply();
        CREATE TRIGGER tr_statistics_entry_hours_update AFTER UPDATE ON statistics.statistics_entry
            REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION statistics.statistics_entry_hours_apply();
        CREATE TRIGGER tr_statistics_entry_hours_delete AFTER DELETE ON statistics.statistics_entry
            REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION statistics.statistics_entry_hours_apply();
        CREATE TRIGGER tr_statistics_entry_hours_truncate AFTER TRUNCATE ON statistics.statistics_entry
            FOR EACH STATEMENT EXECUTE FUNCTION statistics.statistics_entry_hours_truncate();
        """;

    /// <summary>
    /// Rebuilds every hour from the entries in one grouped pass. Run in the transaction that holds
    /// <see cref="StatisticsEntryTotals.LockSql"/> and installs the triggers, so no write lands in between.
    /// </summary>
    public static readonly string RebuildSql = $"""
        DELETE FROM {Table};
        INSERT INTO {Table} ({Key}, entry_count, null_distance_count, positive_distance_count, positive_distance_sum,
            bad_distance_count)
        {Aggregate($"SELECT {Columns}, 1 AS sign FROM statistics.statistics_entry")};
        """;

    public const string UninstallSql = """
        DROP TRIGGER IF EXISTS tr_statistics_entry_hours_insert ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_hours_update ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_hours_delete ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_hours_truncate ON statistics.statistics_entry;
        DROP FUNCTION IF EXISTS statistics.statistics_entry_hours_apply();
        DROP FUNCTION IF EXISTS statistics.statistics_entry_hours_truncate();
        """;

    /// <summary>Installs the triggers and rebuilds the hours on a PostgreSQL database made without migrations.</summary>
    public static async Task InstallAsync(StatisticsDbContext storage, CancellationToken cancellationToken = default)
    {
        if (!storage.Database.IsNpgsql()) return;
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        await storage.Database.ExecuteSqlRawAsync(StatisticsEntryTotals.LockSql + "\n" + InstallSql + "\n" + RebuildSql, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}

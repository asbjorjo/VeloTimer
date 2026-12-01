using Microsoft.EntityFrameworkCore;

namespace VeloTime.Module.Statistics.Storage;

/// <summary>
/// PostgreSQL upkeep of <see cref="Model.StatisticsEntryHour"/>: AFTER statement triggers on
/// <c>statistics.statistics_entry</c> collect the (item, facility, profile, UTC hour) keys of each statement's valid,
/// profile-linked inserted, deleted and updated rows (transition tables), take a transaction advisory lock per key in
/// key order, and then recompute each key from the entries: a best entry cannot be maintained by deltas once it is
/// deleted or invalidated. The locks make a concurrent writer of the same hour wait for this transaction and read its
/// committed entries, so the hours stay exact. Counters follow <see cref="StatisticsEntryTotals"/>. The recompute
/// reads <c>ix_statistics_entry_profile_facility_time</c>. The migration installs this with <see cref="InstallSql"/>;
/// databases made with <c>EnsureCreated</c> (tests) call <see cref="InstallAsync"/>.
/// </summary>
public static class StatisticsEntryHours
{
    private const string Table = "statistics.statistics_entry_hour";
    private const string PositiveFinite = "distance_metres > 0 AND distance_metres <= 1.7976931348623157e308";
    private const string Hour = "date_trunc('hour', time_end, 'UTC')";

    private static string Keys(string source) => $"""
        SELECT DISTINCT statistics_item_id, facility_id, stats_profile_user_id, {Hour} AS hour_start
        FROM ({source}) AS changed
        WHERE is_valid AND stats_profile_user_id IS NOT NULL
        """;

    private static string Lock(string keys) => $"""
        PERFORM pg_advisory_xact_lock(hashtextextended('statistics-entry-hour:' || k.statistics_item_id::text || ':' ||
                k.facility_id::text || ':' || k.stats_profile_user_id::text || ':' || extract(epoch FROM k.hour_start)::text, 0))
        FROM ({keys}
            ORDER BY statistics_item_id, facility_id, stats_profile_user_id, hour_start) AS k;
        """;

    private static string Entries(string key) => $"""
        FROM statistics.statistics_entry e
        WHERE e.is_valid AND e.statistics_item_id = {key}.statistics_item_id
            AND e.stats_profile_user_id = {key}.stats_profile_user_id AND e.facility_id = {key}.facility_id
            AND e.time_end >= {key}.hour_start AND e.time_end < {key}.hour_start + interval '1 hour'
        """;

    /// <summary>Recomputes the given keys from the entries: upserts hours that have entries, deletes the rest.</summary>
    private static string Recompute(string keys) => $"""
        WITH keys AS ({keys}),
        agg AS (
            SELECT k.statistics_item_id, k.facility_id, k.hour_start, k.stats_profile_user_id,
                   a.entry_count, a.null_distance_count, a.positive_distance_count, a.positive_distance_sum,
                   a.bad_distance_count, b.id AS best_entry_id, b.duration AS best_duration, b.time_end AS best_time_end
            FROM keys k
            CROSS JOIN LATERAL (
                SELECT count(*)::bigint AS entry_count,
                       count(*) FILTER (WHERE e.distance_metres IS NULL)::bigint AS null_distance_count,
                       count(*) FILTER (WHERE e.{PositiveFinite})::bigint AS positive_distance_count,
                       coalesce(sum(e.distance_metres::numeric) FILTER (WHERE e.{PositiveFinite}), 0) AS positive_distance_sum,
                       count(*) FILTER (WHERE e.distance_metres IS NOT NULL AND NOT (e.{PositiveFinite}))::bigint AS bad_distance_count
                {Entries("k")}) a
            LEFT JOIN LATERAL (
                SELECT e.id, e.duration, e.time_end
                {Entries("k")}
                ORDER BY e.duration, e.time_end, e.id
                LIMIT 1) b ON true
        ),
        removed AS (
            DELETE FROM {Table} t USING agg
            WHERE agg.entry_count = 0 AND t.statistics_item_id = agg.statistics_item_id
                AND t.facility_id = agg.facility_id AND t.hour_start = agg.hour_start
                AND t.stats_profile_user_id = agg.stats_profile_user_id
        )
        INSERT INTO {Table} AS t (statistics_item_id, facility_id, hour_start, stats_profile_user_id, entry_count,
            null_distance_count, positive_distance_count, positive_distance_sum, bad_distance_count,
            best_entry_id, best_duration, best_time_end)
        SELECT statistics_item_id, facility_id, hour_start, stats_profile_user_id, entry_count,
            null_distance_count, positive_distance_count, positive_distance_sum, bad_distance_count,
            best_entry_id, best_duration, best_time_end
        FROM agg WHERE entry_count > 0
        ORDER BY statistics_item_id, facility_id, hour_start, stats_profile_user_id
        ON CONFLICT (statistics_item_id, facility_id, hour_start, stats_profile_user_id) DO UPDATE SET
            entry_count = excluded.entry_count,
            null_distance_count = excluded.null_distance_count,
            positive_distance_count = excluded.positive_distance_count,
            positive_distance_sum = excluded.positive_distance_sum,
            bad_distance_count = excluded.bad_distance_count,
            best_entry_id = excluded.best_entry_id,
            best_duration = excluded.best_duration,
            best_time_end = excluded.best_time_end;
        """;

    private const string Columns = "statistics_item_id, facility_id, stats_profile_user_id, is_valid, time_end";

    private static string Apply(string source) => Lock(Keys(source)) + "\n" + Recompute(Keys(source));

    /// <summary>Creates (or replaces) the trigger functions and triggers. Idempotent.</summary>
    public static readonly string InstallSql = $"""
        CREATE OR REPLACE FUNCTION statistics.statistics_entry_hours_apply() RETURNS trigger
        LANGUAGE plpgsql AS $fn$
        BEGIN
            IF TG_OP = 'INSERT' THEN
                {Apply($"SELECT {Columns} FROM new_rows")}
            ELSIF TG_OP = 'DELETE' THEN
                {Apply($"SELECT {Columns} FROM old_rows")}
            ELSE
                {Apply($"SELECT {Columns} FROM new_rows UNION ALL SELECT {Columns} FROM old_rows")}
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
        INSERT INTO {Table} (statistics_item_id, facility_id, hour_start, stats_profile_user_id, entry_count,
            null_distance_count, positive_distance_count, positive_distance_sum, bad_distance_count,
            best_entry_id, best_duration, best_time_end)
        SELECT g.statistics_item_id, g.facility_id, g.hour_start, g.stats_profile_user_id, g.entry_count,
            g.null_distance_count, g.positive_distance_count, g.positive_distance_sum, g.bad_distance_count,
            b.id, b.duration, b.time_end
        FROM (
            SELECT statistics_item_id, facility_id, {Hour} AS hour_start, stats_profile_user_id,
                   count(*)::bigint AS entry_count,
                   count(*) FILTER (WHERE distance_metres IS NULL)::bigint AS null_distance_count,
                   count(*) FILTER (WHERE {PositiveFinite})::bigint AS positive_distance_count,
                   coalesce(sum(distance_metres::numeric) FILTER (WHERE {PositiveFinite}), 0) AS positive_distance_sum,
                   count(*) FILTER (WHERE distance_metres IS NOT NULL AND NOT ({PositiveFinite}))::bigint AS bad_distance_count
            FROM statistics.statistics_entry
            WHERE is_valid AND stats_profile_user_id IS NOT NULL
            GROUP BY 1, 2, 3, 4) g
        JOIN (
            SELECT DISTINCT ON (statistics_item_id, facility_id, {Hour}, stats_profile_user_id)
                   statistics_item_id, facility_id, {Hour} AS hour_start, stats_profile_user_id, id, duration, time_end
            FROM statistics.statistics_entry
            WHERE is_valid AND stats_profile_user_id IS NOT NULL
            ORDER BY statistics_item_id, facility_id, {Hour}, stats_profile_user_id, duration, time_end, id) b
            USING (statistics_item_id, facility_id, hour_start, stats_profile_user_id);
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

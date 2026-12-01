using Microsoft.EntityFrameworkCore;

namespace VeloTime.Module.Statistics.Storage;

/// <summary>
/// PostgreSQL upkeep of <see cref="Model.StatisticsEntryTotal"/>: AFTER statement triggers on
/// <c>statistics.statistics_entry</c> fold each statement's inserted, deleted and updated rows (transition tables)
/// into per (item, profile, facility) deltas and add them to the totals in the writer's transaction. Only valid
/// entries with a profile count. Distances follow the lap rules in the Statistics API (<c>LapDistance</c>): positive
/// finite snapshots are summed, null and bad (zero, negative or nonfinite) snapshots are counted, so the reader can
/// apply the item's Fixed or CourseLayout mode. The migration installs this with <see cref="InstallSql"/>; databases
/// made with <c>EnsureCreated</c> (tests) call <see cref="InstallAsync"/>.
/// </summary>
public static class StatisticsEntryTotals
{
    private const string Table = "statistics.statistics_entry_total";
    private const string PositiveFinite = "distance_metres > 0 AND distance_metres <= 1.7976931348623157e308";

    private static string Aggregate(string source) => $"""
        SELECT statistics_item_key, stats_profile_user_id, facility_key,
               sum(sign)::bigint,
               coalesce(sum(sign) FILTER (WHERE distance_metres IS NULL), 0)::bigint,
               coalesce(sum(sign) FILTER (WHERE {PositiveFinite}), 0)::bigint,
               coalesce(sum(sign * distance_metres::numeric) FILTER (WHERE {PositiveFinite}), 0),
               coalesce(sum(sign) FILTER (WHERE distance_metres IS NOT NULL AND NOT ({PositiveFinite})), 0)::bigint
        FROM ({source}) AS changed
        WHERE is_valid AND stats_profile_user_id IS NOT NULL
        GROUP BY statistics_item_key, stats_profile_user_id, facility_key
        """;

    private static string Upsert(string source) => $"""
        INSERT INTO {Table} AS t (statistics_item_key, stats_profile_user_id, facility_key, entry_count,
            null_distance_count, positive_distance_count, positive_distance_sum, bad_distance_count)
        SELECT * FROM ({Aggregate(source)}
            ) AS delta (statistics_item_key, stats_profile_user_id, facility_key, entry_count,
                null_distance_count, positive_distance_count, positive_distance_sum, bad_distance_count)
        WHERE entry_count <> 0 OR null_distance_count <> 0 OR positive_distance_count <> 0
            OR positive_distance_sum <> 0 OR bad_distance_count <> 0
        ORDER BY statistics_item_key, stats_profile_user_id, facility_key
        ON CONFLICT (statistics_item_key, stats_profile_user_id, facility_key) DO UPDATE SET
            entry_count = t.entry_count + excluded.entry_count,
            null_distance_count = t.null_distance_count + excluded.null_distance_count,
            positive_distance_count = t.positive_distance_count + excluded.positive_distance_count,
            positive_distance_sum = t.positive_distance_sum + excluded.positive_distance_sum,
            bad_distance_count = t.bad_distance_count + excluded.bad_distance_count;
        """;

    private const string Columns = "statistics_item_key, stats_profile_user_id, facility_key, is_valid, distance_metres";

    /// <summary>Creates (or replaces) the trigger function and triggers. Idempotent.</summary>
    public static readonly string InstallSql = $"""
        CREATE OR REPLACE FUNCTION statistics.statistics_entry_totals_apply() RETURNS trigger
        LANGUAGE plpgsql AS $fn$
        BEGIN
            IF TG_OP = 'INSERT' THEN
                {Upsert($"SELECT {Columns}, 1 AS sign FROM new_rows")}
            ELSIF TG_OP = 'DELETE' THEN
                {Upsert($"SELECT {Columns}, -1 AS sign FROM old_rows")}
            ELSE
                {Upsert($"SELECT {Columns}, 1 AS sign FROM new_rows UNION ALL SELECT {Columns}, -1 AS sign FROM old_rows")}
            END IF;
            RETURN NULL;
        END
        $fn$;

        CREATE OR REPLACE FUNCTION statistics.statistics_entry_totals_truncate() RETURNS trigger
        LANGUAGE plpgsql AS $fn$
        BEGIN
            -- DELETE, not TRUNCATE: a TRUNCATE that names both tables would otherwise fail on the totals in use.
            DELETE FROM {Table};
            RETURN NULL;
        END
        $fn$;

        DROP TRIGGER IF EXISTS tr_statistics_entry_totals_insert ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_totals_update ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_totals_delete ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_totals_truncate ON statistics.statistics_entry;
        CREATE TRIGGER tr_statistics_entry_totals_insert AFTER INSERT ON statistics.statistics_entry
            REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION statistics.statistics_entry_totals_apply();
        CREATE TRIGGER tr_statistics_entry_totals_update AFTER UPDATE ON statistics.statistics_entry
            REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION statistics.statistics_entry_totals_apply();
        CREATE TRIGGER tr_statistics_entry_totals_delete AFTER DELETE ON statistics.statistics_entry
            REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION statistics.statistics_entry_totals_apply();
        CREATE TRIGGER tr_statistics_entry_totals_truncate AFTER TRUNCATE ON statistics.statistics_entry
            FOR EACH STATEMENT EXECUTE FUNCTION statistics.statistics_entry_totals_truncate();
        """;

    /// <summary>Blocks entry writers (readers continue) until the transaction ends.</summary>
    public const string LockSql = "LOCK TABLE statistics.statistics_entry IN SHARE ROW EXCLUSIVE MODE;";

    /// <summary>
    /// Rebuilds every total from the entries. Run in the transaction that holds <see cref="LockSql"/> and installs
    /// the triggers, so no write lands between the rebuild and the triggers taking over.
    /// </summary>
    public static readonly string RebuildSql = $"""
        DELETE FROM {Table};
        {Upsert($"SELECT {Columns}, 1 AS sign FROM statistics.statistics_entry")}
        """;

    public const string UninstallSql = """
        DROP TRIGGER IF EXISTS tr_statistics_entry_totals_insert ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_totals_update ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_totals_delete ON statistics.statistics_entry;
        DROP TRIGGER IF EXISTS tr_statistics_entry_totals_truncate ON statistics.statistics_entry;
        DROP FUNCTION IF EXISTS statistics.statistics_entry_totals_apply();
        DROP FUNCTION IF EXISTS statistics.statistics_entry_totals_truncate();
        """;

    /// <summary>Installs the triggers and rebuilds the totals on a PostgreSQL database made without migrations.</summary>
    public static async Task InstallAsync(StatisticsDbContext storage, CancellationToken cancellationToken = default)
    {
        if (!storage.Database.IsNpgsql()) return;
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        await storage.Database.ExecuteSqlRawAsync(LockSql + "\n" + InstallSql + "\n" + RebuildSql, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}

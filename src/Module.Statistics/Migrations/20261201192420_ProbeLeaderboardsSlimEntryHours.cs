using Microsoft.EntityFrameworkCore.Migrations;
using VeloTime.Module.Statistics.Storage;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// Leaderboards probe each (item, rider, facility) on <c>ix_statistics_entry_rider_best</c> instead of reading an
    /// hourly best, so the hours keep only lap counters, maintained by delta triggers that never read the entries.
    /// That frees <c>ix_statistics_entry_profile_facility_time</c> (the old triggers' recompute index), and the
    /// rider-best index replaces <c>ix_statistics_entry_hall_of_fame_duration</c>. Concurrent builds run outside a
    /// transaction; every step tolerates a re-run from any interrupted state (#227, #229).
    /// </summary>
    public partial class ProbeLeaderboardsSlimEntryHours : Migration
    {
        private const string RiderBest = "ix_statistics_entry_rider_best";
        private const string RiderBestColumns = "(statistics_item_id, stats_profile_user_id, facility_id, duration, time_end, id)";
        private const string HallOfFameDuration = "ix_statistics_entry_hall_of_fame_duration";
        private const string ProfileFacilityTime = "ix_statistics_entry_profile_facility_time";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The new index first, so Hall of Fame and leaderboards always have a probe index.
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{RiderBest};", suppressTransaction: true);
            migrationBuilder.Sql(
                $"CREATE INDEX CONCURRENTLY {RiderBest} ON statistics.statistics_entry {RiderBestColumns} WHERE is_valid;",
                suppressTransaction: true);

            // One transaction under the entry write lock: the delta triggers replace the recompute triggers before the
            // best columns they wrote go away. The counters are already exact, so no rebuild is needed.
            migrationBuilder.Sql(StatisticsEntryTotals.LockSql);
            migrationBuilder.Sql(StatisticsEntryHoursDeltaV1.InstallSql);
            migrationBuilder.Sql("""
                ALTER TABLE statistics.statistics_entry_hour
                    DROP COLUMN IF EXISTS best_entry_id,
                    DROP COLUMN IF EXISTS best_duration,
                    DROP COLUMN IF EXISTS best_time_end;
                DELETE FROM statistics.statistics_entry_hour WHERE entry_count = 0;
                """);

            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{HallOfFameDuration};", suppressTransaction: true);
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{ProfileFacilityTime};", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the indexes and columns; the hours' best columns stay empty until a full recompute (alpha: no
            // data-preserving downgrade). The delta triggers stay, since the recompute triggers' source is gone.
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{ProfileFacilityTime};", suppressTransaction: true);
            migrationBuilder.Sql(
                $"CREATE INDEX CONCURRENTLY {ProfileFacilityTime} ON statistics.statistics_entry " +
                "(statistics_item_id, stats_profile_user_id, facility_id, time_end) INCLUDE (duration, id, distance_metres) WHERE is_valid;",
                suppressTransaction: true);
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{HallOfFameDuration};", suppressTransaction: true);
            migrationBuilder.Sql(
                $"CREATE INDEX CONCURRENTLY {HallOfFameDuration} ON statistics.statistics_entry " +
                "(statistics_item_id, stats_profile_user_id, duration, time_end, id) INCLUDE (distance_metres, facility_id) WHERE is_valid;",
                suppressTransaction: true);
            migrationBuilder.Sql("""
                ALTER TABLE statistics.statistics_entry_hour
                    ADD COLUMN IF NOT EXISTS best_entry_id uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
                    ADD COLUMN IF NOT EXISTS best_duration interval NOT NULL DEFAULT interval '0',
                    ADD COLUMN IF NOT EXISTS best_time_end timestamp with time zone NOT NULL DEFAULT '0001-01-01';
                """);
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{RiderBest};", suppressTransaction: true);
        }
    }
}

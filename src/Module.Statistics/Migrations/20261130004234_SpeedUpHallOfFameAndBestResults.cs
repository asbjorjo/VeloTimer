using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class SpeedUpHallOfFameAndBestResults : Migration
    {
        // Concurrent index builds run outside a transaction, so an interrupted run (for example a
        // command timeout on a large statistics_entry table) can leave any of these indexes built,
        // half-built (INVALID) or missing without recording the migration. Every step therefore
        // drops the index if it exists and builds it again, so a re-run converges from any state.
        private const string HallOfFameDuration =
            "CREATE INDEX CONCURRENTLY ix_statistics_entry_hall_of_fame_duration ON statistics.statistics_entry " +
            "(statistics_item_id, stats_profile_user_id, duration, time_end, id) INCLUDE (distance_metres) WHERE is_valid;";
        private const string HallOfFameSpeed =
            "CREATE INDEX CONCURRENTLY ix_statistics_entry_hall_of_fame_speed ON statistics.statistics_entry " +
            "(statistics_item_id, stats_profile_user_id, speed DESC, time_end, id) WHERE is_valid;";
        private const string TimeEndCovering =
            "CREATE INDEX CONCURRENTLY ix_statistics_entry_time_end_id ON statistics.statistics_entry " +
            "(time_end, id) INCLUDE (is_valid, statistics_item_id, stats_profile_user_id, duration, speed, facility_id);";
        private const string TimeEndPlain =
            "CREATE INDEX CONCURRENTLY ix_statistics_entry_time_end_id ON statistics.statistics_entry (time_end, id);";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Rebuild(migrationBuilder, "ix_statistics_entry_hall_of_fame_duration", HallOfFameDuration);
            Rebuild(migrationBuilder, "ix_statistics_entry_hall_of_fame_speed", HallOfFameSpeed);
            Rebuild(migrationBuilder, "ix_statistics_entry_time_end_id", TimeEndCovering);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Drop(migrationBuilder, "ix_statistics_entry_hall_of_fame_duration");
            Drop(migrationBuilder, "ix_statistics_entry_hall_of_fame_speed");
            Rebuild(migrationBuilder, "ix_statistics_entry_time_end_id", TimeEndPlain);
        }

        private static void Rebuild(MigrationBuilder migrationBuilder, string name, string create)
        {
            Drop(migrationBuilder, name);
            migrationBuilder.Sql(create, suppressTransaction: true);
        }

        private static void Drop(MigrationBuilder migrationBuilder, string name) =>
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{name};", suppressTransaction: true);
    }
}

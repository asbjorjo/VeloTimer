using System;
using Microsoft.EntityFrameworkCore.Migrations;
using VeloTime.Module.Statistics.Storage;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddStatisticsEntryHours : Migration
    {
        private const string EntryIndex = "ix_statistics_entry_profile_facility_time";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The triggers' recompute reads this index, so it is built first. A concurrent build runs outside a
            // transaction and can be interrupted: drop-if-exists then build keeps every re-run convergent.
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{EntryIndex};", suppressTransaction: true);
            migrationBuilder.Sql(
                $"CREATE INDEX CONCURRENTLY {EntryIndex} ON statistics.statistics_entry " +
                "(statistics_item_id, stats_profile_user_id, facility_id, time_end) INCLUDE (duration, id, distance_metres) " +
                "WHERE is_valid;",
                suppressTransaction: true);

            migrationBuilder.CreateTable(
                name: "statistics_entry_hour",
                schema: "statistics",
                columns: table => new
                {
                    statistics_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hour_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    stats_profile_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_count = table.Column<long>(type: "bigint", nullable: false),
                    null_distance_count = table.Column<long>(type: "bigint", nullable: false),
                    positive_distance_count = table.Column<long>(type: "bigint", nullable: false),
                    positive_distance_sum = table.Column<decimal>(type: "numeric", nullable: false),
                    bad_distance_count = table.Column<long>(type: "bigint", nullable: false),
                    best_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    best_duration = table.Column<TimeSpan>(type: "interval", nullable: false),
                    best_time_end = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_statistics_entry_hour", x => new { x.statistics_item_id, x.facility_id, x.hour_start, x.stats_profile_user_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_hour_item_hour",
                schema: "statistics",
                table: "statistics_entry_hour",
                columns: new[] { "statistics_item_id", "hour_start" });

            // One transaction: writers wait while the triggers are installed and the hours are rebuilt from the
            // entries, so the hours start exact. A failed run rolls back whole and can be re-run.
            migrationBuilder.Sql(StatisticsEntryTotals.LockSql);
            migrationBuilder.Sql(StatisticsEntryHoursRecomputeV1.InstallSql);
            migrationBuilder.Sql(StatisticsEntryHoursRecomputeV1.RebuildSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(StatisticsEntryHoursRecomputeV1.UninstallSql);
            migrationBuilder.DropTable(
                name: "statistics_entry_hour",
                schema: "statistics");
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{EntryIndex};", suppressTransaction: true);
        }
    }
}

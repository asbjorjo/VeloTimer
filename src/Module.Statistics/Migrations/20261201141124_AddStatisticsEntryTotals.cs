using System;
using Microsoft.EntityFrameworkCore.Migrations;
using VeloTime.Module.Statistics.Storage;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddStatisticsEntryTotals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "statistics_entry_total",
                schema: "statistics",
                columns: table => new
                {
                    statistics_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stats_profile_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_count = table.Column<long>(type: "bigint", nullable: false),
                    null_distance_count = table.Column<long>(type: "bigint", nullable: false),
                    positive_distance_count = table.Column<long>(type: "bigint", nullable: false),
                    positive_distance_sum = table.Column<decimal>(type: "numeric", nullable: false),
                    bad_distance_count = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_statistics_entry_total", x => new { x.statistics_item_id, x.stats_profile_user_id, x.facility_id });
                });

            // One transaction: writers wait while the triggers are installed and the totals are rebuilt from the
            // entries, so the totals start exact. A failed run rolls back whole and can be re-run.
            migrationBuilder.Sql(StatisticsEntryTotals.LockSql);
            migrationBuilder.Sql(StatisticsEntryTotalsV1.InstallSql);
            migrationBuilder.Sql(StatisticsEntryTotalsV1.RebuildSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(StatisticsEntryTotalsV1.UninstallSql);
            migrationBuilder.DropTable(
                name: "statistics_entry_total",
                schema: "statistics");
        }
    }
}

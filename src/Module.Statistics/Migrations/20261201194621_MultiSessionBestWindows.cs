using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class MultiSessionBestWindows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "session_best_only",
                schema: "statistics",
                table: "statistics_item_config",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "session_best_only",
                schema: "statistics",
                table: "statistics_config_version",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Owner decision 2026-12-01: keep every window for the short Multi items (500 m, 1000 m) but only each
            // session's best for the long ones (3000 m and up). Applies to all history, so the versions change too.
            migrationBuilder.Sql("""
                UPDATE statistics.statistics_item_config AS config
                SET session_best_only = item.distance >= 3000
                FROM statistics.statistics_item AS item
                WHERE config.discriminator = 'MultiStatisticsItemConfig' AND item.id = config.statistics_item_id;

                UPDATE statistics.statistics_config_version AS version
                SET session_best_only = true
                FROM statistics.statistics_item_config AS config
                WHERE config.id = version.statistics_item_config_id AND config.session_best_only;
                """);

            // Rebuild the long windows from history. Skipped when nothing changed or there are no passings.
            migrationBuilder.Sql("""
                INSERT INTO statistics.recompute_request (reason, created_at_utc, attempts)
                SELECT 'Definition', now() AT TIME ZONE 'UTC', 0
                WHERE EXISTS (SELECT 1 FROM statistics.passing_fact)
                  AND EXISTS (SELECT 1 FROM statistics.statistics_item_config WHERE session_best_only);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "session_best_only",
                schema: "statistics",
                table: "statistics_item_config");

            migrationBuilder.DropColumn(
                name: "session_best_only",
                schema: "statistics",
                table: "statistics_config_version");
        }
    }
}

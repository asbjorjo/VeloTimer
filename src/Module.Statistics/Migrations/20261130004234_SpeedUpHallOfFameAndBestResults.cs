using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class SpeedUpHallOfFameAndBestResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Some databases lack the old index (a failed concurrent build from
            // statistics_entry_admin_paging_index was dropped by hand), so the drop must
            // tolerate its absence.
            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS statistics.ix_statistics_entry_time_end_id;",
                suppressTransaction: true);

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_hall_of_fame_duration",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_id", "stats_profile_user_id", "duration", "time_end", "id" },
                filter: "is_valid")
                .Annotation("Npgsql:CreatedConcurrently", true)
                .Annotation("Npgsql:IndexInclude", new[] { "distance_metres" });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_hall_of_fame_speed",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_id", "stats_profile_user_id", "speed", "time_end", "id" },
                descending: new[] { false, false, true, false, false },
                filter: "is_valid")
                .Annotation("Npgsql:CreatedConcurrently", true);

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_time_end_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "time_end", "id" })
                .Annotation("Npgsql:CreatedConcurrently", true)
                .Annotation("Npgsql:IndexInclude", new[] { "is_valid", "statistics_item_id", "stats_profile_user_id", "duration", "speed", "facility_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_hall_of_fame_duration",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_hall_of_fame_speed",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_time_end_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_time_end_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "time_end", "id" })
                .Annotation("Npgsql:CreatedConcurrently", true);
        }
    }
}

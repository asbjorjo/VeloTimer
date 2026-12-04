using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class statistics_riding_sessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "session_id",
                schema: "statistics",
                table: "statistics_entry",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "session_id",
                schema: "statistics",
                table: "sample",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "riding_session",
                schema: "statistics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    transponder_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_passing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    end_passing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    time_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    time_end = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    passing_count = table.Column<int>(type: "integer", nullable: false),
                    sample_count = table.Column<int>(type: "integer", nullable: false),
                    distance_metres = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_riding_session", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sample_session",
                schema: "statistics",
                table: "sample",
                column: "session_id");

            migrationBuilder.CreateIndex(
                name: "ix_riding_session_facility_time",
                schema: "statistics",
                table: "riding_session",
                columns: new[] { "facility_id", "time_end" });

            migrationBuilder.CreateIndex(
                name: "ix_riding_session_transponder_time",
                schema: "statistics",
                table: "riding_session",
                columns: new[] { "transponder_id", "time_start", "time_end" });

            // Existing samples and entries carry no session yet: queue one full-history recompute to fill the
            // sessions table and the links. Skipped on an empty database (fresh installs and tests).
            migrationBuilder.Sql("""
                INSERT INTO statistics.recompute_request (reason, created_at_utc, attempts)
                SELECT 'Manual', now() AT TIME ZONE 'UTC', 0
                WHERE EXISTS (SELECT 1 FROM statistics.passing_fact)
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "riding_session",
                schema: "statistics");

            migrationBuilder.DropIndex(
                name: "ix_sample_session",
                schema: "statistics",
                table: "sample");

            migrationBuilder.DropColumn(
                name: "session_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropColumn(
                name: "session_id",
                schema: "statistics",
                table: "sample");
        }
    }
}

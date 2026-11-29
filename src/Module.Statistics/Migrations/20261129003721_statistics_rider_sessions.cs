using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class statistics_rider_sessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "max_speed",
                schema: "statistics",
                table: "riding_session",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "moving_time",
                schema: "statistics",
                table: "riding_session",
                type: "interval",
                nullable: false,
                defaultValue: new TimeSpan(0, 0, 0, 0, 0));

            migrationBuilder.AddColumn<Guid>(
                name: "stats_profile_user_id",
                schema: "statistics",
                table: "riding_session",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "valid_entry_count",
                schema: "statistics",
                table: "riding_session",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_session",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "session_id", "stats_profile_user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_riding_session_owner_time",
                schema: "statistics",
                table: "riding_session",
                columns: new[] { "stats_profile_user_id", "time_start" });

            // Stored sessions have no owner, moving time, top speed or valid count yet: rebuild them once.
            // Skipped on an empty database (fresh installs and tests).
            migrationBuilder.Sql("""
                INSERT INTO statistics.recompute_request (reason, created_at_utc, attempts)
                SELECT 'Manual', now() AT TIME ZONE 'UTC', 0
                WHERE EXISTS (SELECT 1 FROM statistics.passing_fact)
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_session",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_riding_session_owner_time",
                schema: "statistics",
                table: "riding_session");

            migrationBuilder.DropColumn(
                name: "max_speed",
                schema: "statistics",
                table: "riding_session");

            migrationBuilder.DropColumn(
                name: "moving_time",
                schema: "statistics",
                table: "riding_session");

            migrationBuilder.DropColumn(
                name: "stats_profile_user_id",
                schema: "statistics",
                table: "riding_session");

            migrationBuilder.DropColumn(
                name: "valid_entry_count",
                schema: "statistics",
                table: "riding_session");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class RidingSessionSport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Constant defaults are metadata-only in PostgreSQL 11+, and they are the backfill: every facility was
            // track cycling with a one-hour gap until now, so no recompute is needed (docs/multi-sport-plan.md).
            migrationBuilder.AddColumn<TimeSpan>(
                name: "session_gap",
                schema: "statistics",
                table: "riding_session",
                type: "interval",
                nullable: false,
                defaultValue: new TimeSpan(0, 1, 0, 0, 0));

            migrationBuilder.AddColumn<string>(
                name: "sport_type",
                schema: "statistics",
                table: "riding_session",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "TrackCycling");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "session_gap",
                schema: "statistics",
                table: "riding_session");

            migrationBuilder.DropColumn(
                name: "sport_type",
                schema: "statistics",
                table: "riding_session");
        }
    }
}

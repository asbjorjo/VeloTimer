using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddTransponderBatteryWarnings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "transponder_battery_warning",
                schema: "statistics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    transponder_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_start_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    session_end_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    passings = table.Column<int>(type: "integer", nullable: false),
                    poor_passings = table.Column<int>(type: "integer", nullable: false),
                    low_strength_passings = table.Column<int>(type: "integer", nullable: false),
                    low_hits_passings = table.Column<int>(type: "integer", nullable: false),
                    low_battery_passings = table.Column<int>(type: "integer", nullable: false),
                    detected_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    delivered_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    abandoned_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    not_before_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transponder_battery_warning", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_transponder_battery_warning_pending",
                schema: "statistics",
                table: "transponder_battery_warning",
                columns: new[] { "not_before_utc", "detected_at_utc" },
                filter: "delivered_at_utc IS NULL AND abandoned_at_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_transponder_battery_warning_transponder_detected",
                schema: "statistics",
                table: "transponder_battery_warning",
                columns: new[] { "transponder_id", "detected_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_transponder_battery_warning_session",
                schema: "statistics",
                table: "transponder_battery_warning",
                column: "session_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "transponder_battery_warning",
                schema: "statistics");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddFacilityConditionsHour : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "facility_conditions_hour",
                schema: "statistics",
                columns: table => new
                {
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hour_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    environment = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    pressure = table.Column<double>(type: "double precision", nullable: true),
                    temperature = table.Column<double>(type: "double precision", nullable: true),
                    relative_humidity = table.Column<double>(type: "double precision", nullable: true),
                    temperature_source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    outside_temperature = table.Column<double>(type: "double precision", nullable: false),
                    outside_relative_humidity = table.Column<double>(type: "double precision", nullable: false),
                    air_density = table.Column<double>(type: "double precision", nullable: true),
                    air_density_estimated = table.Column<bool>(type: "boolean", nullable: false),
                    synced_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_facility_conditions_hour", x => new { x.facility_id, x.hour_start });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "facility_conditions_hour",
                schema: "statistics");
        }
    }
}

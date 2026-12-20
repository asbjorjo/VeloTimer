using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Facilities.Migrations
{
    /// <inheritdoc />
    public partial class AddFacilityAtmosphere : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "atmospheric_conditions",
                schema: "facility",
                table: "facility",
                type: "boolean",
                nullable: false,
                // Existing facilities, and rows the previous release inserts during a rollout, show conditions.
                defaultValue: true);

            migrationBuilder.AddColumn<double>(
                name: "elevation",
                schema: "facility",
                table: "facility",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "environment",
                schema: "facility",
                table: "facility",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                // Every facility so far is an indoor hall; also the value for rows the previous release inserts.
                defaultValue: "Indoor");

            migrationBuilder.AddColumn<double>(
                name: "indoor_relative_humidity",
                schema: "facility",
                table: "facility",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "indoor_temperature",
                schema: "facility",
                table: "facility",
                type: "double precision",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "atmospheric_conditions",
                schema: "facility",
                table: "facility");

            migrationBuilder.DropColumn(
                name: "elevation",
                schema: "facility",
                table: "facility");

            migrationBuilder.DropColumn(
                name: "environment",
                schema: "facility",
                table: "facility");

            migrationBuilder.DropColumn(
                name: "indoor_relative_humidity",
                schema: "facility",
                table: "facility");

            migrationBuilder.DropColumn(
                name: "indoor_temperature",
                schema: "facility",
                table: "facility");
        }
    }
}

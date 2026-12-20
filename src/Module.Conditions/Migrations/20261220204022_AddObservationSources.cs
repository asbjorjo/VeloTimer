using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Conditions.Migrations
{
    /// <inheritdoc />
    public partial class AddObservationSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cursor",
                schema: "conditions",
                table: "source",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "station",
                schema: "conditions",
                table: "source",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "station_distance",
                schema: "conditions",
                table: "source",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "station_elevation",
                schema: "conditions",
                table: "source",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "station_name",
                schema: "conditions",
                table: "source",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "cursor",
                schema: "conditions",
                table: "source");

            migrationBuilder.DropColumn(
                name: "station",
                schema: "conditions",
                table: "source");

            migrationBuilder.DropColumn(
                name: "station_distance",
                schema: "conditions",
                table: "source");

            migrationBuilder.DropColumn(
                name: "station_elevation",
                schema: "conditions",
                table: "source");

            migrationBuilder.DropColumn(
                name: "station_name",
                schema: "conditions",
                table: "source");
        }
    }
}

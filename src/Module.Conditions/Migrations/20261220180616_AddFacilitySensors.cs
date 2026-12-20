using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Conditions.Migrations
{
    /// <inheritdoc />
    public partial class AddFacilitySensors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_source_facility_id_kind",
                schema: "conditions",
                table: "source");

            migrationBuilder.AddColumn<string>(
                name: "placement",
                schema: "conditions",
                table: "source",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sensor_key",
                schema: "conditions",
                table: "source",
                type: "character varying(120)",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AlterColumn<double>(
                name: "temperature",
                schema: "conditions",
                table: "reading",
                type: "double precision",
                nullable: true,
                oldClrType: typeof(double),
                oldType: "double precision");

            migrationBuilder.AlterColumn<double>(
                name: "relative_humidity",
                schema: "conditions",
                table: "reading",
                type: "double precision",
                nullable: true,
                oldClrType: typeof(double),
                oldType: "double precision");

            migrationBuilder.AlterColumn<double>(
                name: "pressure_sea_level",
                schema: "conditions",
                table: "reading",
                type: "double precision",
                nullable: true,
                oldClrType: typeof(double),
                oldType: "double precision");

            migrationBuilder.AddColumn<bool>(
                name: "rolled_up",
                schema: "conditions",
                table: "reading",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_source_facility_id_kind_sensor_key",
                schema: "conditions",
                table: "source",
                columns: new[] { "facility_id", "kind", "sensor_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_source_facility_id_kind_sensor_key",
                schema: "conditions",
                table: "source");

            migrationBuilder.DropColumn(
                name: "placement",
                schema: "conditions",
                table: "source");

            migrationBuilder.DropColumn(
                name: "sensor_key",
                schema: "conditions",
                table: "source");

            migrationBuilder.DropColumn(
                name: "rolled_up",
                schema: "conditions",
                table: "reading");

            migrationBuilder.AlterColumn<double>(
                name: "temperature",
                schema: "conditions",
                table: "reading",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0,
                oldClrType: typeof(double),
                oldType: "double precision",
                oldNullable: true);

            migrationBuilder.AlterColumn<double>(
                name: "relative_humidity",
                schema: "conditions",
                table: "reading",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0,
                oldClrType: typeof(double),
                oldType: "double precision",
                oldNullable: true);

            migrationBuilder.AlterColumn<double>(
                name: "pressure_sea_level",
                schema: "conditions",
                table: "reading",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0,
                oldClrType: typeof(double),
                oldType: "double precision",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_source_facility_id_kind",
                schema: "conditions",
                table: "source",
                columns: new[] { "facility_id", "kind" },
                unique: true);
        }
    }
}

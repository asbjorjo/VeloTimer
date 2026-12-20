using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Conditions.Migrations
{
    /// <inheritdoc />
    public partial class InitialConditions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "conditions");

            migrationBuilder.CreateTable(
                name: "source",
                schema: "conditions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    next_fetch_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    claimed_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_modified = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    last_query = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_source", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "reading",
                schema: "conditions",
                columns: table => new
                {
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    temperature = table.Column<double>(type: "double precision", nullable: false),
                    relative_humidity = table.Column<double>(type: "double precision", nullable: false),
                    pressure_sea_level = table.Column<double>(type: "double precision", nullable: false),
                    pressure = table.Column<double>(type: "double precision", nullable: true),
                    air_density = table.Column<double>(type: "double precision", nullable: true),
                    wind_speed = table.Column<double>(type: "double precision", nullable: true),
                    wind_from_direction = table.Column<double>(type: "double precision", nullable: true),
                    fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reading", x => new { x.source_id, x.time });
                    table.ForeignKey(
                        name: "fk_reading_source_source_id",
                        column: x => x.source_id,
                        principalSchema: "conditions",
                        principalTable: "source",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reading_facility_id_time",
                schema: "conditions",
                table: "reading",
                columns: new[] { "facility_id", "time" });

            migrationBuilder.CreateIndex(
                name: "ix_source_facility_id_kind",
                schema: "conditions",
                table: "source",
                columns: new[] { "facility_id", "kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_source_next_fetch_at",
                schema: "conditions",
                table: "source",
                column: "next_fetch_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reading",
                schema: "conditions");

            migrationBuilder.DropTable(
                name: "source",
                schema: "conditions");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class DernyPacedEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "derny_paced",
                schema: "statistics",
                table: "statistics_entry",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "derny_presence",
                schema: "statistics",
                columns: table => new
                {
                    transponder_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    time_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    time_end = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_derny_presence", x => new { x.transponder_id, x.facility_id, x.time_start });
                });

            migrationBuilder.CreateTable(
                name: "derny_transponder",
                schema: "statistics",
                columns: table => new
                {
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    transponder_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_derny_transponder", x => new { x.facility_id, x.transponder_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_derny_presence_facility_end",
                schema: "statistics",
                table: "derny_presence",
                columns: new[] { "facility_id", "time_end", "time_start" });

            migrationBuilder.CreateIndex(
                name: "ix_derny_transponder_transponder",
                schema: "statistics",
                table: "derny_transponder",
                column: "transponder_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "derny_presence",
                schema: "statistics");

            migrationBuilder.DropTable(
                name: "derny_transponder",
                schema: "statistics");

            migrationBuilder.DropColumn(
                name: "derny_paced",
                schema: "statistics",
                table: "statistics_entry");
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Facilities.Migrations
{
    /// <inheritdoc />
    public partial class facilities_time_zone : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "time_zone",
                schema: "facility",
                table: "facility",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                // Existing facilities are in Norway; the API requires a zone for new ones.
                defaultValue: "Europe/Oslo");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "time_zone",
                schema: "facility",
                table: "facility");
        }
    }
}

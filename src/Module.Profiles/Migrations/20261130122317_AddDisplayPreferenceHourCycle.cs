using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Profiles.Migrations
{
    /// <inheritdoc />
    public partial class AddDisplayPreferenceHourCycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "hour_cycle",
                schema: "profiles",
                table: "display_preference",
                type: "text",
                nullable: true,
                collation: "C");

            migrationBuilder.AddCheckConstraint(
                name: "ck_display_preference_hour_cycle",
                schema: "profiles",
                table: "display_preference",
                sql: "hour_cycle IS NULL OR hour_cycle IN ('h12', 'h23')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_display_preference_hour_cycle",
                schema: "profiles",
                table: "display_preference");

            migrationBuilder.DropColumn(
                name: "hour_cycle",
                schema: "profiles",
                table: "display_preference");
        }
    }
}

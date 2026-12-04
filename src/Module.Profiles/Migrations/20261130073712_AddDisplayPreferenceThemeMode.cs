using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Profiles.Migrations
{
    /// <inheritdoc />
    public partial class AddDisplayPreferenceThemeMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "theme_mode",
                schema: "profiles",
                table: "display_preference",
                type: "text",
                nullable: true,
                collation: "C");

            migrationBuilder.AddCheckConstraint(
                name: "ck_display_preference_theme_mode",
                schema: "profiles",
                table: "display_preference",
                sql: "theme_mode IS NULL OR theme_mode IN ('system', 'light', 'dark')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_display_preference_theme_mode",
                schema: "profiles",
                table: "display_preference");

            migrationBuilder.DropColumn(
                name: "theme_mode",
                schema: "profiles",
                table: "display_preference");
        }
    }
}

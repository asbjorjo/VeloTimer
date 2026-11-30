using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Profiles.Migrations
{
    /// <inheritdoc />
    public partial class AddDisplayPreferenceDateFormat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "date_format",
                schema: "profiles",
                table: "display_preference",
                type: "text",
                nullable: true,
                collation: "C");

            migrationBuilder.AddCheckConstraint(
                name: "ck_display_preference_date_format",
                schema: "profiles",
                table: "display_preference",
                sql: "date_format IS NULL OR date_format IN ('yyyy-MM-dd', 'dd.MM.yyyy', 'dd/MM/yyyy', 'MM/dd/yyyy')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_display_preference_date_format",
                schema: "profiles",
                table: "display_preference");

            migrationBuilder.DropColumn(
                name: "date_format",
                schema: "profiles",
                table: "display_preference");
        }
    }
}

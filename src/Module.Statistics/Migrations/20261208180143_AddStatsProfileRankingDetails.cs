using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddStatsProfileRankingDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "birth_year",
                schema: "statistics",
                table: "stats_profile",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "gender",
                schema: "statistics",
                table: "stats_profile",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_stats_profile_gender",
                schema: "statistics",
                table: "stats_profile",
                sql: "gender IN ('Female', 'Male')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stats_profile_gender",
                schema: "statistics",
                table: "stats_profile");

            migrationBuilder.DropColumn(
                name: "birth_year",
                schema: "statistics",
                table: "stats_profile");

            migrationBuilder.DropColumn(
                name: "gender",
                schema: "statistics",
                table: "stats_profile");
        }
    }
}

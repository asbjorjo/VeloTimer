using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class ItemSportFilter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_statistics_item_hall_of_fame_category",
                schema: "statistics",
                table: "statistics_item");

            migrationBuilder.AddColumn<string>(
                name: "sport",
                schema: "statistics",
                table: "statistics_item",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_statistics_item_sport_hall_of_fame_category",
                schema: "statistics",
                table: "statistics_item",
                columns: new[] { "sport", "hall_of_fame_category" },
                unique: true,
                filter: "hall_of_fame_category IS NOT NULL")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_statistics_item_sport_hall_of_fame_category",
                schema: "statistics",
                table: "statistics_item");

            migrationBuilder.DropColumn(
                name: "sport",
                schema: "statistics",
                table: "statistics_item");

            migrationBuilder.CreateIndex(
                name: "ux_statistics_item_hall_of_fame_category",
                schema: "statistics",
                table: "statistics_item",
                column: "hall_of_fame_category",
                unique: true);
        }
    }
}

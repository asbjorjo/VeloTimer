using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddHallOfFameCategory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "hall_of_fame_category",
                schema: "statistics",
                table: "statistics_item",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_statistics_item_hall_of_fame_category",
                schema: "statistics",
                table: "statistics_item",
                column: "hall_of_fame_category",
                unique: true);

            // Today's fixed Hall of Fame categories were item names; carry them over to the items that hold them, so
            // links keep working. A name shared by several items stays without a category (it was ambiguous before
            // too). The lap categories come from each facility's layout, so no item gets "lap" or "laps".
            migrationBuilder.Sql("""
                UPDATE statistics.statistics_item AS item
                SET hall_of_fame_category = item.name
                WHERE item.name IN ('200m', '1000m', '3000m', '4000m')
                  AND item.hall_of_fame_category IS NULL
                  AND (SELECT count(*) FROM statistics.statistics_item AS same WHERE same.name = item.name) = 1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_statistics_item_hall_of_fame_category",
                schema: "statistics",
                table: "statistics_item");

            migrationBuilder.DropColumn(
                name: "hall_of_fame_category",
                schema: "statistics",
                table: "statistics_item");
        }
    }
}

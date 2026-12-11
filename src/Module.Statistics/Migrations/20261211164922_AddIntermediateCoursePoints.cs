using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddIntermediateCoursePoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid[]>(
                name: "intermediate_course_point_ids",
                schema: "statistics",
                table: "statistics_item_config",
                type: "uuid[]",
                nullable: true,
                defaultValue: new Guid[0]);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "intermediate_course_point_ids",
                schema: "statistics",
                table: "statistics_item_config");
        }
    }
}

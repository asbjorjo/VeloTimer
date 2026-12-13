using Microsoft.EntityFrameworkCore.Migrations;
using NetTopologySuite.Geometries;

#nullable disable

namespace VeloTime.Module.Facilities.Migrations
{
    /// <inheritdoc />
    public partial class AddLayoutOutlineAndFacilityLocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:btree_gist", ",,")
                .Annotation("Npgsql:PostgresExtension:postgis", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:public.btree_gist", ",,");

            migrationBuilder.AddColumn<Point>(
                name: "location",
                schema: "facility",
                table: "facility",
                type: "geography (Point, 4326)",
                nullable: true);

            migrationBuilder.AddColumn<LineString>(
                name: "outline",
                schema: "facility",
                table: "course_layout",
                type: "geography (LineString, 4326)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "outline_source",
                schema: "facility",
                table: "course_layout",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_course_layout_outline",
                schema: "facility",
                table: "course_layout",
                sql: "outline IS NULL OR (ST_NPoints(outline::geometry) BETWEEN 3 AND 2000 AND ST_IsValid(outline::geometry))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_course_layout_outline",
                schema: "facility",
                table: "course_layout");

            migrationBuilder.DropColumn(
                name: "location",
                schema: "facility",
                table: "facility");

            migrationBuilder.DropColumn(
                name: "outline",
                schema: "facility",
                table: "course_layout");

            migrationBuilder.DropColumn(
                name: "outline_source",
                schema: "facility",
                table: "course_layout");

            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:public.btree_gist", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:btree_gist", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:postgis", ",,");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceBirthYearWithBirthDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "birth_date",
                schema: "statistics",
                table: "stats_profile",
                type: "date",
                nullable: true);

            // A rider who set only a birth year keeps their age group: 1 January of that year, until they change it.
            // birth_year stays for the previous release during the rollout and is dropped in the next release.
            migrationBuilder.Sql("""
                UPDATE statistics.stats_profile
                SET birth_date = make_date(birth_year, 1, 1)
                WHERE birth_year IS NOT NULL AND birth_date IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "birth_date",
                schema: "statistics",
                table: "stats_profile");
        }
    }
}

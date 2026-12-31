using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Access.Migrations
{
    /// <inheritdoc />
    public partial class AddRidingTeamPowerSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "power_shared_at",
                schema: "access",
                table: "riding_team_person",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "power_shared_at",
                schema: "access",
                table: "riding_team_person");
        }
    }
}

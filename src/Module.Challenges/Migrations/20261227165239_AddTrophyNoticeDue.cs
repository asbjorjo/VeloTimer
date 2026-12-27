using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Challenges.Migrations
{
    /// <inheritdoc />
    public partial class AddTrophyNoticeDue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "notice_due_at_utc",
                schema: "challenges",
                table: "trophy",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_trophy_notice_due",
                schema: "challenges",
                table: "trophy",
                column: "notice_due_at_utc",
                filter: "notice_due_at_utc IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_trophy_notice_due",
                schema: "challenges",
                table: "trophy");

            migrationBuilder.DropColumn(
                name: "notice_due_at_utc",
                schema: "challenges",
                table: "trophy");
        }
    }
}

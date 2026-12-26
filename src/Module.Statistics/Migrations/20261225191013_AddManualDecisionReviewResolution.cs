using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddManualDecisionReviewResolution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "resolution",
                schema: "statistics",
                table: "manual_decision_review",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "resolved_at_utc",
                schema: "statistics",
                table: "manual_decision_review",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "resolved_by_user_id",
                schema: "statistics",
                table: "manual_decision_review",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "resolved_entry_id",
                schema: "statistics",
                table: "manual_decision_review",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "resolution",
                schema: "statistics",
                table: "manual_decision_review");

            migrationBuilder.DropColumn(
                name: "resolved_at_utc",
                schema: "statistics",
                table: "manual_decision_review");

            migrationBuilder.DropColumn(
                name: "resolved_by_user_id",
                schema: "statistics",
                table: "manual_decision_review");

            migrationBuilder.DropColumn(
                name: "resolved_entry_id",
                schema: "statistics",
                table: "manual_decision_review");
        }
    }
}

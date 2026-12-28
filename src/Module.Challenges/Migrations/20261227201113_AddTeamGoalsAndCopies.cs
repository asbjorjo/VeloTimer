using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Challenges.Migrations
{
    /// <inheritdoc />
    public partial class AddTeamGoalsAndCopies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "copied_from_team_id",
                schema: "challenges",
                table: "challenge_team",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "goal_level",
                schema: "challenges",
                table: "challenge_team",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<double[]>(
                name: "team_goals",
                schema: "challenges",
                table: "challenge",
                type: "double precision[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.CreateIndex(
                name: "ix_challenge_team_copied_from_team_id",
                schema: "challenges",
                table: "challenge_team",
                column: "copied_from_team_id");

            migrationBuilder.AddForeignKey(
                name: "fk_challenge_team_challenge_team_copied_from_team_id",
                schema: "challenges",
                table: "challenge_team",
                column: "copied_from_team_id",
                principalSchema: "challenges",
                principalTable: "challenge_team",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_challenge_team_challenge_team_copied_from_team_id",
                schema: "challenges",
                table: "challenge_team");

            migrationBuilder.DropIndex(
                name: "ix_challenge_team_copied_from_team_id",
                schema: "challenges",
                table: "challenge_team");

            migrationBuilder.DropColumn(
                name: "copied_from_team_id",
                schema: "challenges",
                table: "challenge_team");

            migrationBuilder.DropColumn(
                name: "goal_level",
                schema: "challenges",
                table: "challenge_team");

            migrationBuilder.DropColumn(
                name: "team_goals",
                schema: "challenges",
                table: "challenge");
        }
    }
}

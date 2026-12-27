using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Challenges.Migrations
{
    /// <inheritdoc />
    public partial class AddTeams : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "team_name",
                schema: "challenges",
                table: "trophy",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "id",
                schema: "challenges",
                table: "challenge_participant",
                type: "uuid",
                nullable: false,
                defaultValueSql: "gen_random_uuid()");

            migrationBuilder.AddColumn<Guid>(
                name: "team_id",
                schema: "challenges",
                table: "challenge_participant",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "team_best_members",
                schema: "challenges",
                table: "challenge",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "team_maximum_members",
                schema: "challenges",
                table: "challenge",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "team_rule",
                schema: "challenges",
                table: "challenge",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "teams_only",
                schema: "challenges",
                table: "challenge",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "challenge_team",
                schema: "challenges",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    captain_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    invite_token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    score = table.Column<double>(type: "double precision", nullable: true),
                    rank = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_challenge_team", x => x.id);
                    table.UniqueConstraint("ak_teams_challenge_id_id", x => new { x.challenge_id, x.id });
                    table.ForeignKey(
                        name: "fk_challenge_team_challenge_challenge_id",
                        column: x => x.challenge_id,
                        principalSchema: "challenges",
                        principalTable: "challenge",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_challenge_participant_challenge_id_team_id",
                schema: "challenges",
                table: "challenge_participant",
                columns: new[] { "challenge_id", "team_id" });

            migrationBuilder.CreateIndex(
                name: "ix_challenge_participant_id",
                schema: "challenges",
                table: "challenge_participant",
                column: "id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_challenge_teams",
                schema: "challenges",
                table: "challenge",
                sql: "(team_rule IS NULL) = (team_maximum_members IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_challenge_team_challenge_id_name_key",
                schema: "challenges",
                table: "challenge_team",
                columns: new[] { "challenge_id", "name_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_challenge_team_invite_token",
                schema: "challenges",
                table: "challenge_team",
                column: "invite_token",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_challenge_participant_teams_challenge_id_team_id",
                schema: "challenges",
                table: "challenge_participant",
                columns: new[] { "challenge_id", "team_id" },
                principalSchema: "challenges",
                principalTable: "challenge_team",
                principalColumns: new[] { "challenge_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_challenge_participant_teams_challenge_id_team_id",
                schema: "challenges",
                table: "challenge_participant");

            migrationBuilder.DropTable(
                name: "challenge_team",
                schema: "challenges");

            migrationBuilder.DropIndex(
                name: "ix_challenge_participant_challenge_id_team_id",
                schema: "challenges",
                table: "challenge_participant");

            migrationBuilder.DropIndex(
                name: "ix_challenge_participant_id",
                schema: "challenges",
                table: "challenge_participant");

            migrationBuilder.DropCheckConstraint(
                name: "ck_challenge_teams",
                schema: "challenges",
                table: "challenge");

            migrationBuilder.DropColumn(
                name: "team_name",
                schema: "challenges",
                table: "trophy");

            migrationBuilder.DropColumn(
                name: "id",
                schema: "challenges",
                table: "challenge_participant");

            migrationBuilder.DropColumn(
                name: "team_id",
                schema: "challenges",
                table: "challenge_participant");

            migrationBuilder.DropColumn(
                name: "team_best_members",
                schema: "challenges",
                table: "challenge");

            migrationBuilder.DropColumn(
                name: "team_maximum_members",
                schema: "challenges",
                table: "challenge");

            migrationBuilder.DropColumn(
                name: "team_rule",
                schema: "challenges",
                table: "challenge");

            migrationBuilder.DropColumn(
                name: "teams_only",
                schema: "challenges",
                table: "challenge");
        }
    }
}

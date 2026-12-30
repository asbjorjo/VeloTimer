using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Access.Migrations
{
    /// <inheritdoc />
    public partial class AddRidingTeams : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "riding_team",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    rider_link = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    coach_link = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_riding_team", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "riding_team_person",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    team_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    manages = table.Column<bool>(type: "boolean", nullable: false),
                    joined_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    shares_after = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    left_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ended_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_riding_team_person", x => x.id);
                    table.ForeignKey(
                        name: "fk_riding_team_person_riding_team_team_id",
                        column: x => x.team_id,
                        principalSchema: "access",
                        principalTable: "riding_team",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_riding_team_coach_link",
                schema: "access",
                table: "riding_team",
                column: "coach_link",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_riding_team_rider_link",
                schema: "access",
                table: "riding_team",
                column: "rider_link",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_riding_team_person_team_id_user_id",
                schema: "access",
                table: "riding_team_person",
                columns: new[] { "team_id", "user_id" },
                unique: true,
                filter: "left_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_riding_team_person_user_id",
                schema: "access",
                table: "riding_team_person",
                column: "user_id",
                filter: "left_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "riding_team_person",
                schema: "access");

            migrationBuilder.DropTable(
                name: "riding_team",
                schema: "access");
        }
    }
}

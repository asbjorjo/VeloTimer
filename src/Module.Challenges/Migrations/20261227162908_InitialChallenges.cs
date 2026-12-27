using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace VeloTime.Module.Challenges.Migrations
{
    /// <inheritdoc />
    public partial class InitialChallenges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "challenges");

            migrationBuilder.CreateTable(
                name: "challenge",
                schema: "challenges",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    english_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    english_description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    norwegian_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    norwegian_description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    sport = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    all_facilities = table.Column<bool>(type: "boolean", nullable: false),
                    metric = table.Column<int>(type: "integer", nullable: false),
                    statistics_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    item_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    enrolment = table.Column<int>(type: "integer", nullable: false),
                    placement_trophies = table.Column<bool>(type: "boolean", nullable: false),
                    settling_hours = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    published_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    rules_set_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    held_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    hold_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    finish_requested_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    final_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    archived_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    refresh_due_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    standings_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    standings_problem = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    recompute_pending = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_challenge", x => x.id);
                    table.CheckConstraint("ck_challenge_final", "(status = 'Final') = (final_at_utc IS NOT NULL)");
                    table.CheckConstraint("ck_challenge_period", "to_utc > from_utc");
                });

            migrationBuilder.CreateTable(
                name: "challenge_audit",
                schema: "challenges",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_challenge_audit", x => x.id);
                    table.ForeignKey(
                        name: "fk_challenge_audit_challenge_challenge_id",
                        column: x => x.challenge_id,
                        principalSchema: "challenges",
                        principalTable: "challenge",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "challenge_facility",
                schema: "challenges",
                columns: table => new
                {
                    challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_challenge_facility", x => new { x.challenge_id, x.facility_id });
                    table.ForeignKey(
                        name: "fk_challenge_facility_challenge_challenge_id",
                        column: x => x.challenge_id,
                        principalSchema: "challenges",
                        principalTable: "challenge",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "challenge_goal",
                schema: "challenges",
                columns: table => new
                {
                    challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    level = table.Column<int>(type: "integer", nullable: false),
                    target = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_challenge_goal", x => new { x.challenge_id, x.level });
                    table.ForeignKey(
                        name: "fk_challenge_goal_challenge_challenge_id",
                        column: x => x.challenge_id,
                        principalSchema: "challenges",
                        principalTable: "challenge",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "challenge_participant",
                schema: "challenges",
                columns: table => new
                {
                    challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    joined_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    left_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_challenge_participant", x => new { x.challenge_id, x.user_id });
                    table.ForeignKey(
                        name: "fk_challenge_participant_challenge_challenge_id",
                        column: x => x.challenge_id,
                        principalSchema: "challenges",
                        principalTable: "challenge",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "challenge_result",
                schema: "challenges",
                columns: table => new
                {
                    challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rank = table.Column<int>(type: "integer", nullable: true),
                    score = table.Column<double>(type: "double precision", nullable: false),
                    laps = table.Column<long>(type: "bigint", nullable: true),
                    distance_metres = table.Column<double>(type: "double precision", nullable: true),
                    result_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    goal_level = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_challenge_result", x => new { x.challenge_id, x.user_id });
                    table.ForeignKey(
                        name: "fk_challenge_result_challenge_challenge_id",
                        column: x => x.challenge_id,
                        principalSchema: "challenges",
                        principalTable: "challenge",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "challenge_score",
                schema: "challenges",
                columns: table => new
                {
                    challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rank = table.Column<int>(type: "integer", nullable: true),
                    score = table.Column<double>(type: "double precision", nullable: false),
                    laps = table.Column<long>(type: "bigint", nullable: true),
                    distance_metres = table.Column<double>(type: "double precision", nullable: true),
                    result_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    goal_level = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_challenge_score", x => new { x.challenge_id, x.user_id });
                    table.ForeignKey(
                        name: "fk_challenge_score_challenge_challenge_id",
                        column: x => x.challenge_id,
                        principalSchema: "challenges",
                        principalTable: "challenge",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "trophy",
                schema: "challenges",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    level = table.Column<int>(type: "integer", nullable: false),
                    english_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    norwegian_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    places = table.Column<string[]>(type: "text[]", nullable: false),
                    from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    metric = table.Column<int>(type: "integer", nullable: false),
                    item_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    score = table.Column<double>(type: "double precision", nullable: false),
                    rank = table.Column<int>(type: "integer", nullable: true),
                    goal_target = table.Column<double>(type: "double precision", nullable: true),
                    artwork = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    awarded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    withdrawn_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    withdrawn_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    withdrawn_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_trophy", x => x.id);
                    table.ForeignKey(
                        name: "fk_trophy_challenge_challenge_id",
                        column: x => x.challenge_id,
                        principalSchema: "challenges",
                        principalTable: "challenge",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_challenge_refresh_due",
                schema: "challenges",
                table: "challenge",
                column: "refresh_due_at_utc",
                filter: "status = 'Published'");

            migrationBuilder.CreateIndex(
                name: "ix_challenge_audit_challenge_id_id",
                schema: "challenges",
                table: "challenge_audit",
                columns: new[] { "challenge_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_challenge_facility_facility_id",
                schema: "challenges",
                table: "challenge_facility",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_challenge_participant_user_id",
                schema: "challenges",
                table: "challenge_participant",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_challenge_result_challenge_id_rank",
                schema: "challenges",
                table: "challenge_result",
                columns: new[] { "challenge_id", "rank" });

            migrationBuilder.CreateIndex(
                name: "ix_challenge_result_user_id",
                schema: "challenges",
                table: "challenge_result",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_challenge_score_challenge_id_rank",
                schema: "challenges",
                table: "challenge_score",
                columns: new[] { "challenge_id", "rank" });

            migrationBuilder.CreateIndex(
                name: "ix_challenge_score_user_id",
                schema: "challenges",
                table: "challenge_score",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_trophy_challenge_id_user_id_kind",
                schema: "challenges",
                table: "trophy",
                columns: new[] { "challenge_id", "user_id", "kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_trophy_user_id_awarded_at_utc",
                schema: "challenges",
                table: "trophy",
                columns: new[] { "user_id", "awarded_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "challenge_audit",
                schema: "challenges");

            migrationBuilder.DropTable(
                name: "challenge_facility",
                schema: "challenges");

            migrationBuilder.DropTable(
                name: "challenge_goal",
                schema: "challenges");

            migrationBuilder.DropTable(
                name: "challenge_participant",
                schema: "challenges");

            migrationBuilder.DropTable(
                name: "challenge_result",
                schema: "challenges");

            migrationBuilder.DropTable(
                name: "challenge_score",
                schema: "challenges");

            migrationBuilder.DropTable(
                name: "trophy",
                schema: "challenges");

            migrationBuilder.DropTable(
                name: "challenge",
                schema: "challenges");
        }
    }
}

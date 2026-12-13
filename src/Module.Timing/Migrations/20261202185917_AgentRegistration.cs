using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Timing.Migrations
{
    /// <inheritdoc />
    public partial class AgentRegistration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "agent_status",
                schema: "timing",
                table: "installation",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                // Existing installations were in use before onboarding existed, so they start Active. The default
                // also covers the previous release, which still creates installations without a status during the
                // rollout. New code always writes the status.
                defaultValue: "Active");

            migrationBuilder.CreateTable(
                name: "agent_credential",
                schema: "timing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    installation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    secret_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    used_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_credential", x => x.id);
                    table.ForeignKey(
                        name: "fk_agent_credential_installation_installation_id",
                        column: x => x.installation_id,
                        principalSchema: "timing",
                        principalTable: "installation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_installation_agent_id",
                schema: "timing",
                table: "installation",
                column: "agent_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_agent_credential_installation_id_kind",
                schema: "timing",
                table: "agent_credential",
                columns: new[] { "installation_id", "kind" });

            migrationBuilder.CreateIndex(
                name: "ix_agent_credential_secret_hash",
                schema: "timing",
                table: "agent_credential",
                column: "secret_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_credential",
                schema: "timing");

            migrationBuilder.DropIndex(
                name: "ix_installation_agent_id",
                schema: "timing",
                table: "installation");

            migrationBuilder.DropColumn(
                name: "agent_status",
                schema: "timing",
                table: "installation");
        }
    }
}

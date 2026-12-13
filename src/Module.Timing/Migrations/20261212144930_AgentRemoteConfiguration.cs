using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Timing.Migrations
{
    /// <inheritdoc />
    public partial class AgentRemoteConfiguration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "configuration_schema_id",
                schema: "timing",
                table: "installation",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "agent_configuration_schema",
                schema: "timing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    agent_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    sections_json = table.Column<string>(type: "jsonb", nullable: false),
                    reported_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_configuration_schema", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "agent_configuration_secret",
                schema: "timing",
                columns: table => new
                {
                    installation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    path = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ciphertext = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_configuration_secret", x => new { x.installation_id, x.path });
                    table.ForeignKey(
                        name: "fk_agent_configuration_secret_installation_installation_id",
                        column: x => x.installation_id,
                        principalSchema: "timing",
                        principalTable: "installation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_configuration_status",
                schema: "timing",
                columns: table => new
                {
                    installation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    errors = table.Column<string>(type: "jsonb", nullable: false),
                    local_overrides = table.Column<string>(type: "jsonb", nullable: false),
                    reported_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_configuration_status", x => x.installation_id);
                    table.ForeignKey(
                        name: "fk_agent_configuration_status_installation_installation_id",
                        column: x => x.installation_id,
                        principalSchema: "timing",
                        principalTable: "installation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_configuration_version",
                schema: "timing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    installation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    values_json = table.Column<string>(type: "jsonb", nullable: false),
                    secret_keys = table.Column<string>(type: "jsonb", nullable: false),
                    changed_secret_keys = table.Column<string>(type: "jsonb", nullable: false),
                    schema_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_configuration_version", x => x.id);
                    table.ForeignKey(
                        name: "fk_agent_configuration_version_agent_configuration_schema_sche",
                        column: x => x.schema_id,
                        principalSchema: "timing",
                        principalTable: "agent_configuration_schema",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_agent_configuration_version_installation_installation_id",
                        column: x => x.installation_id,
                        principalSchema: "timing",
                        principalTable: "installation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_installation_configuration_schema_id",
                schema: "timing",
                table: "installation",
                column: "configuration_schema_id");

            migrationBuilder.CreateIndex(
                name: "ix_agent_configuration_schema_agent_type_content_hash",
                schema: "timing",
                table: "agent_configuration_schema",
                columns: new[] { "agent_type", "content_hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_agent_configuration_schema_agent_type_reported_at",
                schema: "timing",
                table: "agent_configuration_schema",
                columns: new[] { "agent_type", "reported_at" });

            migrationBuilder.CreateIndex(
                name: "ix_agent_configuration_version_installation_id_version",
                schema: "timing",
                table: "agent_configuration_version",
                columns: new[] { "installation_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_agent_configuration_version_schema_id",
                schema: "timing",
                table: "agent_configuration_version",
                column: "schema_id");

            migrationBuilder.AddForeignKey(
                name: "fk_installation_agent_configuration_schema_configuration_schem",
                schema: "timing",
                table: "installation",
                column: "configuration_schema_id",
                principalSchema: "timing",
                principalTable: "agent_configuration_schema",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_installation_agent_configuration_schema_configuration_schem",
                schema: "timing",
                table: "installation");

            migrationBuilder.DropTable(
                name: "agent_configuration_secret",
                schema: "timing");

            migrationBuilder.DropTable(
                name: "agent_configuration_status",
                schema: "timing");

            migrationBuilder.DropTable(
                name: "agent_configuration_version",
                schema: "timing");

            migrationBuilder.DropTable(
                name: "agent_configuration_schema",
                schema: "timing");

            migrationBuilder.DropIndex(
                name: "ix_installation_configuration_schema_id",
                schema: "timing",
                table: "installation");

            migrationBuilder.DropColumn(
                name: "configuration_schema_id",
                schema: "timing",
                table: "installation");
        }
    }
}

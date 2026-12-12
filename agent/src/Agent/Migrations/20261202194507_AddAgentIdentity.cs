using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Agent.Migrations
{
    /// <inheritdoc />
    public partial class AddAgentIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "identity",
                schema: "agent",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    agent_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    agent_secret = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    enrollment_code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    fully_qualified_namespace = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    agent_topic = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    control_topic = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    control_subscription = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    enrolled_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_identity", x => x.id);
                    table.CheckConstraint("ck_identity_single_row", "id = 1");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "identity",
                schema: "agent");
        }
    }
}

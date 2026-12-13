using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Agent.Migrations
{
    /// <inheritdoc />
    public partial class SourceReplayCheckpoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "checkpoint_id",
                schema: "agent",
                table: "replay_request",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "checkpoint_time",
                schema: "agent",
                table: "replay_request",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "new_in_agent_store",
                schema: "agent",
                table: "replay_request",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "checkpoint_id",
                schema: "agent",
                table: "replay_request");

            migrationBuilder.DropColumn(
                name: "checkpoint_time",
                schema: "agent",
                table: "replay_request");

            migrationBuilder.DropColumn(
                name: "new_in_agent_store",
                schema: "agent",
                table: "replay_request");
        }
    }
}

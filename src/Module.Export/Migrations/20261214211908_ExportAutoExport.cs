using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Export.Migrations
{
    /// <inheritdoc />
    public partial class ExportAutoExport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "automatic",
                schema: "export",
                table: "job",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "out_of_date_at",
                schema: "export",
                table: "job",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "update_due_at",
                schema: "export",
                table: "job",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "auto_export",
                schema: "export",
                table: "connection",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "auto_export_from",
                schema: "export",
                table: "connection",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "reconnect_notice_attempts",
                schema: "export",
                table: "connection",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "reconnect_notice_due_at",
                schema: "export",
                table: "connection",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reconnect_notice_id",
                schema: "export",
                table: "connection",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "text_distance_unit",
                schema: "export",
                table: "connection",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "text_language",
                schema: "export",
                table: "connection",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "text_number_locale",
                schema: "export",
                table: "connection",
                type: "character varying(35)",
                maxLength: 35,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "text_speed_unit",
                schema: "export",
                table: "connection",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "session_watch",
                schema: "export",
                columns: table => new
                {
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    due_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_session_watch", x => x.session_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_job_update_due_at",
                schema: "export",
                table: "job",
                column: "update_due_at",
                filter: "update_due_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_connection_reconnect_notice_due_at",
                schema: "export",
                table: "connection",
                column: "reconnect_notice_due_at",
                filter: "reconnect_notice_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_session_watch_due_at",
                schema: "export",
                table: "session_watch",
                column: "due_at");

            migrationBuilder.CreateIndex(
                name: "ix_session_watch_user_id",
                schema: "export",
                table: "session_watch",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "session_watch",
                schema: "export");

            migrationBuilder.DropIndex(
                name: "ix_job_update_due_at",
                schema: "export",
                table: "job");

            migrationBuilder.DropIndex(
                name: "ix_connection_reconnect_notice_due_at",
                schema: "export",
                table: "connection");

            migrationBuilder.DropColumn(
                name: "automatic",
                schema: "export",
                table: "job");

            migrationBuilder.DropColumn(
                name: "out_of_date_at",
                schema: "export",
                table: "job");

            migrationBuilder.DropColumn(
                name: "update_due_at",
                schema: "export",
                table: "job");

            migrationBuilder.DropColumn(
                name: "auto_export",
                schema: "export",
                table: "connection");

            migrationBuilder.DropColumn(
                name: "auto_export_from",
                schema: "export",
                table: "connection");

            migrationBuilder.DropColumn(
                name: "reconnect_notice_attempts",
                schema: "export",
                table: "connection");

            migrationBuilder.DropColumn(
                name: "reconnect_notice_due_at",
                schema: "export",
                table: "connection");

            migrationBuilder.DropColumn(
                name: "reconnect_notice_id",
                schema: "export",
                table: "connection");

            migrationBuilder.DropColumn(
                name: "text_distance_unit",
                schema: "export",
                table: "connection");

            migrationBuilder.DropColumn(
                name: "text_language",
                schema: "export",
                table: "connection");

            migrationBuilder.DropColumn(
                name: "text_number_locale",
                schema: "export",
                table: "connection");

            migrationBuilder.DropColumn(
                name: "text_speed_unit",
                schema: "export",
                table: "connection");
        }
    }
}

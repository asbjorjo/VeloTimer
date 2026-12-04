using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class notifications_rewrite : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Rewrite (docs/notifications-plan.md): the old notifications model is deleted, not migrated.
            migrationBuilder.Sql("""
                DROP TABLE IF EXISTS notifications.account_dismissal CASCADE;
                DROP TABLE IF EXISTS notifications.session_dismissal CASCADE;
                DROP TABLE IF EXISTS notifications.scheduled_work CASCADE;
                DROP TABLE IF EXISTS notifications.refresh_outbox CASCADE;
                DROP TABLE IF EXISTS notifications.snapshot_revision CASCADE;
                DROP TABLE IF EXISTS notifications.notification CASCADE;
                """);

            migrationBuilder.EnsureSchema(
                name: "notifications");

            migrationBuilder.CreateTable(
                name: "notice",
                schema: "notifications",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    english_title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    english_body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    norwegian_bokmal_title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    norwegian_bokmal_body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    audience_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    audience_role = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    recipient_issuer = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    recipient_subject = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    starts_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notice", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "notice_hide",
                schema: "notifications",
                columns: table => new
                {
                    issuer = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    subject = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    notification_id = table.Column<Guid>(type: "uuid", nullable: false),
                    option = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    hidden_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    hidden_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notice_hide", x => new { x.issuer, x.subject, x.notification_id });
                    table.ForeignKey(
                        name: "fk_notice_hide_notice_notification_id",
                        column: x => x.notification_id,
                        principalSchema: "notifications",
                        principalTable: "notice",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_notice_starts_at_utc_ends_at_utc",
                schema: "notifications",
                table: "notice",
                columns: new[] { "starts_at_utc", "ends_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_notice_hide_notification_id",
                schema: "notifications",
                table: "notice_hide",
                column: "notification_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notice_hide",
                schema: "notifications");

            migrationBuilder.DropTable(
                name: "notice",
                schema: "notifications");
        }
    }
}

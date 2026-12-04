using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Displays.Migrations
{
    /// <inheritdoc />
    public partial class InitialDisplays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "displays");

            migrationBuilder.CreateTable(
                name: "display",
                schema: "displays",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    theme = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    language = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    season_start_month = table.Column<int>(type: "integer", nullable: false),
                    season_end_month = table.Column<int>(type: "integer", nullable: false),
                    refresh_seconds = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    footer = table.Column<string>(type: "jsonb", nullable: false),
                    header = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_display", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "display_asset",
                schema: "displays",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    content_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    width = table.Column<int>(type: "integer", nullable: false),
                    height = table.Column<int>(type: "integer", nullable: false),
                    sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    uploaded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_display_asset", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "display_page",
                schema: "displays",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    display_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order = table.Column<int>(type: "integer", nullable: false),
                    title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    duration_seconds = table.Column<int>(type: "integer", nullable: false),
                    layout = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_display_page", x => x.id);
                    table.ForeignKey(
                        name: "fk_display_page_display_display_id",
                        column: x => x.display_id,
                        principalSchema: "displays",
                        principalTable: "display",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "display_asset_use",
                schema: "displays",
                columns: table => new
                {
                    display_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_display_asset_use", x => new { x.display_id, x.asset_id });
                    table.ForeignKey(
                        name: "fk_display_asset_use_display_asset_asset_id",
                        column: x => x.asset_id,
                        principalSchema: "displays",
                        principalTable: "display_asset",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_display_asset_use_display_display_id",
                        column: x => x.display_id,
                        principalSchema: "displays",
                        principalTable: "display",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "display_panel",
                schema: "displays",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slot = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    settings = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_display_panel", x => x.id);
                    table.ForeignKey(
                        name: "fk_display_panel_display_page_page_id",
                        column: x => x.page_id,
                        principalSchema: "displays",
                        principalTable: "display_page",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_display_facility_id",
                schema: "displays",
                table: "display",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_display_slug",
                schema: "displays",
                table: "display",
                column: "slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_display_asset_use_asset_id",
                schema: "displays",
                table: "display_asset_use",
                column: "asset_id");

            migrationBuilder.CreateIndex(
                name: "ix_display_page_display_id_order",
                schema: "displays",
                table: "display_page",
                columns: new[] { "display_id", "order" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_display_panel_page_id_slot",
                schema: "displays",
                table: "display_panel",
                columns: new[] { "page_id", "slot" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "display_asset_use",
                schema: "displays");

            migrationBuilder.DropTable(
                name: "display_panel",
                schema: "displays");

            migrationBuilder.DropTable(
                name: "display_asset",
                schema: "displays");

            migrationBuilder.DropTable(
                name: "display_page",
                schema: "displays");

            migrationBuilder.DropTable(
                name: "display",
                schema: "displays");
        }
    }
}

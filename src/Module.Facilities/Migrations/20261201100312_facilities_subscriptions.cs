using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Facilities.Migrations
{
    /// <inheritdoc />
    public partial class facilities_subscriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "facility_subscription",
                schema: "facility",
                columns: table => new
                {
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    valid_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    changed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    changed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_facility_subscription", x => new { x.facility_id, x.feature });
                    table.ForeignKey(
                        name: "fk_facility_subscription_facility_facility_id",
                        column: x => x.facility_id,
                        principalSchema: "facility",
                        principalTable: "facility",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "facility_subscription_change",
                schema: "facility",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    valid_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    changed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    changed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_facility_subscription_change", x => x.id);
                    table.ForeignKey(
                        name: "fk_facility_subscription_change_facility_facility_id",
                        column: x => x.facility_id,
                        principalSchema: "facility",
                        principalTable: "facility",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_facility_subscription_change_facility_id_changed_at_utc",
                schema: "facility",
                table: "facility_subscription_change",
                columns: new[] { "facility_id", "changed_at_utc" });

            // Decision 2 (docs/facility-subscription-plan.md): existing facilities keep Website and Info screens on, so
            // nothing disappears at deploy. New facilities start with both off (no rows).
            migrationBuilder.Sql("""
                INSERT INTO facility.facility_subscription (facility_id, feature, active, source, note, changed_by, changed_at_utc, version)
                SELECT f.id, x.feature, TRUE, 'manual', 'On for every facility when subscriptions were introduced.', 'migration', now(), 1
                FROM facility.facility f CROSS JOIN (VALUES ('website'), ('displays')) AS x(feature)
                ON CONFLICT DO NOTHING;
                INSERT INTO facility.facility_subscription_change (id, facility_id, feature, active, note, changed_by, changed_at_utc)
                SELECT gen_random_uuid(), s.facility_id, s.feature, s.active, s.note, s.changed_by, s.changed_at_utc
                FROM facility.facility_subscription s
                WHERE s.changed_by = 'migration'
                  AND NOT EXISTS (SELECT 1 FROM facility.facility_subscription_change c
                                  WHERE c.facility_id = s.facility_id AND c.feature = s.feature);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "facility_subscription",
                schema: "facility");

            migrationBuilder.DropTable(
                name: "facility_subscription_change",
                schema: "facility");
        }
    }
}

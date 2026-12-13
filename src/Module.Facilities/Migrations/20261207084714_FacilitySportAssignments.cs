using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Facilities.Migrations
{
    /// <inheritdoc />
    public partial class FacilitySportAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "facility_sport_assignment",
                schema: "facility",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sport = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    session_gap = table.Column<TimeSpan>(type: "interval", nullable: true),
                    primary_metric = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    valid_from_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    valid_to_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_facility_sport_assignment", x => x.id);
                    table.CheckConstraint("ck_facility_sport_assignment_finite_bounds", "(valid_from_utc IS NULL OR isfinite(valid_from_utc)) AND (valid_to_utc IS NULL OR isfinite(valid_to_utc))");
                    table.CheckConstraint("ck_facility_sport_assignment_interval", "valid_from_utc IS NULL OR valid_to_utc IS NULL OR valid_from_utc < valid_to_utc");
                    table.ForeignKey(
                        name: "fk_facility_sport_assignment_facility_facility_id",
                        column: x => x.facility_id,
                        principalSchema: "facility",
                        principalTable: "facility",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_facility_sport_assignment_facility_id_valid_from_utc_valid_",
                schema: "facility",
                table: "facility_sport_assignment",
                columns: new[] { "facility_id", "valid_from_utc", "valid_to_utc" });

            // One sport per facility at any instant; deferrable so an edit can trim and insert in one save.
            migrationBuilder.Sql("""
                ALTER TABLE facility.facility_sport_assignment
                    ADD CONSTRAINT ex_facility_sport_assignment_interval
                    EXCLUDE USING gist
                    (facility_id public.gist_uuid_ops WITH =,
                     tstzrange(valid_from_utc, valid_to_utc, '[)') WITH &&)
                    DEFERRABLE INITIALLY IMMEDIATE;
                """);

            // Every existing facility runs track cycling for all time, today's behaviour, so nothing derived changes.
            migrationBuilder.Sql("""
                INSERT INTO facility.facility_sport_assignment (id, facility_id, sport)
                SELECT gen_random_uuid(), id, 'TrackCycling' FROM facility.facility;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "facility_sport_assignment",
                schema: "facility");
        }
    }
}

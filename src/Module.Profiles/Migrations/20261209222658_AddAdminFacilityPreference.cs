using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Profiles.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminFacilityPreference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "admin_facility_preference",
                schema: "profiles",
                columns: table => new
                {
                    issuer = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    subject = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_facility_preference", x => new { x.issuer, x.subject });
                    table.CheckConstraint("ck_admin_facility_preference_facility_id", "facility_id <> '00000000-0000-0000-0000-000000000000'");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "admin_facility_preference",
                schema: "profiles");
        }
    }
}

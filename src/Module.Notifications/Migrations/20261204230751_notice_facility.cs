using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class notice_facility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "facility_id",
                schema: "notifications",
                table: "notice",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_notice_facility_id",
                schema: "notifications",
                table: "notice",
                column: "facility_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notice_facility_id",
                schema: "notifications",
                table: "notice");

            migrationBuilder.DropColumn(
                name: "facility_id",
                schema: "notifications",
                table: "notice");
        }
    }
}

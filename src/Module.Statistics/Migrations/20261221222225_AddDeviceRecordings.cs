using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddDeviceRecordings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "device_recording",
                schema: "statistics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    device_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    time_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    time_end = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    uploaded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_recording", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "device_sample",
                schema: "statistics",
                columns: table => new
                {
                    recording_id = table.Column<Guid>(type: "uuid", nullable: false),
                    time = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    distance_metres = table.Column<double>(type: "double precision", nullable: true),
                    speed = table.Column<double>(type: "double precision", nullable: true),
                    heart_rate = table.Column<short>(type: "smallint", nullable: true),
                    power = table.Column<int>(type: "integer", nullable: true),
                    cadence = table.Column<short>(type: "smallint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_sample", x => new { x.recording_id, x.time });
                    table.ForeignKey(
                        name: "fk_device_sample_device_recording_recording_id",
                        column: x => x.recording_id,
                        principalSchema: "statistics",
                        principalTable: "device_recording",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_device_recording_user_time",
                schema: "statistics",
                table: "device_recording",
                columns: new[] { "user_id", "time_start", "time_end" });

            migrationBuilder.CreateIndex(
                name: "ux_device_recording_user_hash",
                schema: "statistics",
                table: "device_recording",
                columns: new[] { "user_id", "content_hash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "device_sample",
                schema: "statistics");

            migrationBuilder.DropTable(
                name: "device_recording",
                schema: "statistics");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class DropDeviceSample : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Uploads and deletes wait until the copy and the drop are done; dropping the table needs this lock anyway.
            migrationBuilder.Sql("LOCK TABLE statistics.device_recording IN ACCESS EXCLUSIVE MODE;");
            // What the pods of the release before AddDeviceRecordingData stored after its copy, while it rolled out.
            migrationBuilder.Sql(DeviceRecordingDataCopyV1.Sql);

            migrationBuilder.DropTable(
                name: "device_sample",
                schema: "statistics");

            // The copy leaves uploaded_at alone, so make every stored power best older than its recordings: the processor's
            // sweep then works them out again, with the records the copy brought.
            migrationBuilder.Sql("UPDATE statistics.session_power SET computed_at = '1970-01-01T00:00:00Z';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Empty: the recordings are in device_recording_data.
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
        }
    }
}

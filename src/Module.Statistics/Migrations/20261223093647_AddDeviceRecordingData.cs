using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AddDeviceRecordingData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "device_recording_data",
                schema: "statistics",
                columns: table => new
                {
                    recording_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    time_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    time_deltas = table.Column<int[]>(type: "integer[]", nullable: false),
                    distance_deltas = table.Column<int?[]>(type: "integer[]", nullable: true),
                    speed = table.Column<int?[]>(type: "integer[]", nullable: true),
                    heart_rate = table.Column<short?[]>(type: "smallint[]", nullable: true),
                    power = table.Column<int?[]>(type: "integer[]", nullable: true),
                    cadence = table.Column<short?[]>(type: "smallint[]", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_recording_data", x => x.recording_id);
                    table.ForeignKey(
                        name: "fk_device_recording_data_device_recording_recording_id",
                        column: x => x.recording_id,
                        principalSchema: "statistics",
                        principalTable: "device_recording",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // device_sample is no longer in the model but stays until the next release: the pods of the release before
            // read and write it while this one rolls out.
            migrationBuilder.Sql(DeviceRecordingDataCopyV1.Sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "device_recording_data",
                schema: "statistics");
        }
    }
}

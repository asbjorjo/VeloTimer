using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// Recompute jobs for system-triggered recomputes: what started the job, what changed, and the facility scope.
    /// Additive; nothing is recomputed.
    /// </summary>
    public partial class TrackSystemRecomputeJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "causation_id",
                schema: "statistics",
                table: "recompute_job",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "facility_id",
                schema: "statistics",
                table: "recompute_job",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "trigger",
                schema: "statistics",
                table: "recompute_job",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                // Jobs before this release were all started by an administrator; the previous release keeps
                // inserting rows without a trigger during a rollout.
                defaultValue: "Admin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "causation_id",
                schema: "statistics",
                table: "recompute_job");

            migrationBuilder.DropColumn(
                name: "facility_id",
                schema: "statistics",
                table: "recompute_job");

            migrationBuilder.DropColumn(
                name: "trigger",
                schema: "statistics",
                table: "recompute_job");
        }
    }
}

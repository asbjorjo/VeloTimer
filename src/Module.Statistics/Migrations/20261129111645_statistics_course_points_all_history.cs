using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// Undated admin edits now apply changed course points to all history. Edits made before that added required
    /// checkpoints (or moved start/end points) only from the moment of the edit, so replayed older passings produced
    /// valid entries that skipped the checkpoints. Gives every earlier version the course points of its configuration's
    /// current (open-ended) version, and queues a full recompute when passing facts exist.
    /// </summary>
    public partial class statistics_course_points_all_history : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE statistics.statistics_config_version v
                SET course_point_start = c.course_point_start,
                    course_point_end = c.course_point_end,
                    required_course_layout_id = c.required_course_layout_id,
                    required_course_point_ids = c.required_course_point_ids
                FROM statistics.statistics_config_version c
                WHERE c.statistics_item_config_id = v.statistics_item_config_id
                  AND c.valid_to_utc IS NULL
                  AND v.id <> c.id
                  AND (v.course_point_start <> c.course_point_start
                    OR v.course_point_end <> c.course_point_end
                    OR v.required_course_layout_id IS DISTINCT FROM c.required_course_layout_id
                    OR v.required_course_point_ids <> c.required_course_point_ids);

                INSERT INTO statistics.recompute_request (reason, created_at_utc, attempts)
                SELECT 'Manual', now() AT TIME ZONE 'UTC', 0
                WHERE EXISTS (SELECT 1 FROM statistics.passing_fact);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}

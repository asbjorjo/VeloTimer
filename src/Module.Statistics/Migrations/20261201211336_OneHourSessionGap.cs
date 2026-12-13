using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// The default riding session gap went from 30 minutes to 1 hour. Sessions are only regrouped when their range is
    /// recomputed, so queue a full-history recompute when there are passings. No schema change.
    /// </summary>
    public partial class OneHourSessionGap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO statistics.recompute_request (reason, created_at_utc, attempts)
                SELECT 'Definition', now() AT TIME ZONE 'UTC', 0
                WHERE EXISTS (SELECT 1 FROM statistics.passing_fact);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: a later recompute regroups sessions with whatever gap is configured.
        }
    }
}

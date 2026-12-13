using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// <c>SessionBestOnly</c> became <c>SetBestOnly</c>: Multi windows are kept per set (between track exits) instead
    /// of per riding session. The columns keep their <c>session_best_only</c> name, so the release before still reads
    /// them during a rollout. Windows are only rebuilt when their range is recomputed, so queue a full-history
    /// recompute when there are passings and a configuration uses the option.
    /// </summary>
    public partial class MultiSetBestWindows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO statistics.recompute_request (reason, created_at_utc, attempts)
                SELECT 'Definition', now() AT TIME ZONE 'UTC', 0
                WHERE EXISTS (SELECT 1 FROM statistics.passing_fact)
                  AND EXISTS (SELECT 1 FROM statistics.statistics_config_version WHERE session_best_only);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: a later recompute rebuilds the windows with whatever rule the code holds.
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class RecomputeHandedOverSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Sessions from before owned_until: one with results that are not its owner's changed hands. Recomputing it
            // fills the column. An hour's delay, so that the previous release, which would not fill it, does not take
            // the requests during the rollout.
            migrationBuilder.Sql("""
                INSERT INTO statistics.recompute_request (transponder_id, from_utc, to_utc, reason, created_at_utc, not_before_utc, attempts)
                SELECT s.transponder_id, s.time_start, s.time_end, 'Definition', now(), now() + interval '1 hour', 0
                FROM statistics.riding_session s
                WHERE s.stats_profile_user_id IS NOT NULL AND s.owned_until IS NULL
                  AND EXISTS (SELECT 1 FROM statistics.statistics_entry e
                      WHERE e.session_id = s.id AND e.stats_profile_user_id IS DISTINCT FROM s.stats_profile_user_id);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: the recompute gives the same rows, with owned_until filled.
        }
    }
}

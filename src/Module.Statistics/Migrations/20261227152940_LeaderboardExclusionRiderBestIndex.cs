using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// <c>ix_statistics_entry_rider_best</c> includes leaderboard_exclusion, so leaderboards and Hall of Fame times that probe a rider's fastest results
    /// skip excluded periods without reading the table. One index per migration: a migration Job stopped at its deadline
    /// keeps the indexes it finished. The replacement is built under a temporary name and swapped in, so readers keep an
    /// index while it builds; every step tolerates a re-run from any interrupted state.
    /// </summary>
    public partial class LeaderboardExclusionRiderBestIndex : Migration
    {
        private const string Name = "ix_statistics_entry_rider_best";
        private const string Columns = "(statistics_item_key, stats_profile_user_id, facility_key, duration, time_end, id)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            Replace(migrationBuilder, $"{Columns} INCLUDE (derny_paced, leaderboard_exclusion) WHERE is_valid");

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            Replace(migrationBuilder, $"{Columns} INCLUDE (derny_paced) WHERE is_valid");

        private static void Replace(MigrationBuilder migrationBuilder, string definition)
        {
            const string temporary = Name + "_next";
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{temporary};", suppressTransaction: true);
            migrationBuilder.Sql($"CREATE INDEX CONCURRENTLY {temporary} ON statistics.statistics_entry {definition};",
                suppressTransaction: true);
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{Name};", suppressTransaction: true);
            migrationBuilder.Sql($"ALTER INDEX statistics.{temporary} RENAME TO {Name};", suppressTransaction: true);
        }
    }
}

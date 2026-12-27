using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// <c>ix_statistics_entry_hall_of_fame_speed</c> includes leaderboard_exclusion, so the all-facility lap category of the Hall of Fame
    /// skip excluded periods without reading the table. One index per migration: a migration Job stopped at its deadline
    /// keeps the indexes it finished. The replacement is built under a temporary name and swapped in, so readers keep an
    /// index while it builds; every step tolerates a re-run from any interrupted state.
    /// </summary>
    public partial class LeaderboardExclusionSpeedIndex : Migration
    {
        private const string Name = "ix_statistics_entry_hall_of_fame_speed";
        private const string Columns = "(statistics_item_key, stats_profile_user_id, speed DESC, time_end, id)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            Replace(migrationBuilder, $"{Columns} INCLUDE (leaderboard_exclusion) WHERE is_valid AND NOT derny_paced");

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            Replace(migrationBuilder, $"{Columns} WHERE is_valid AND NOT derny_paced");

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

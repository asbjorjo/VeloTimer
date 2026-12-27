using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// <c>ix_statistics_entry_time_end_id</c> includes leaderboard_exclusion, so the best results of a period
    /// skip excluded periods without reading the table. One index per migration: a migration Job stopped at its deadline
    /// keeps the indexes it finished (<see cref="IndexReplacement"/>).
    /// </summary>
    public partial class LeaderboardExclusionTimeIndex : Migration
    {
        private const string Name = "ix_statistics_entry_time_end_id";
        private const string Columns = "(time_end, id)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            IndexReplacement.Replace(migrationBuilder, Name, $"{Columns} INCLUDE (is_valid, statistics_item_key, stats_profile_user_id, duration, speed, facility_key, leaderboard_exclusion)");

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            IndexReplacement.Replace(migrationBuilder, Name, $"{Columns} INCLUDE (is_valid, statistics_item_key, stats_profile_user_id, duration, speed, facility_key)");
    }
}

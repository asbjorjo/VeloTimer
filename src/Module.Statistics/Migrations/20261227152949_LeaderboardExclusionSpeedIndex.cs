using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// <c>ix_statistics_entry_hall_of_fame_speed</c> includes leaderboard_exclusion, so the all-facility lap category of the Hall of Fame
    /// skips excluded periods without reading the table. One index per migration: a migration Job stopped at its deadline
    /// keeps the indexes it finished (<see cref="IndexReplacement"/>).
    /// </summary>
    public partial class LeaderboardExclusionSpeedIndex : Migration
    {
        private const string Name = "ix_statistics_entry_hall_of_fame_speed";
        private const string Columns = "(statistics_item_key, stats_profile_user_id, speed DESC, time_end, id)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            IndexReplacement.Replace(migrationBuilder, Name, $"{Columns} INCLUDE (leaderboard_exclusion) WHERE is_valid AND NOT derny_paced");

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            IndexReplacement.Replace(migrationBuilder, Name, $"{Columns} WHERE is_valid AND NOT derny_paced");
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// <c>ix_statistics_entry_rider_best</c> includes leaderboard_exclusion, so leaderboards and Hall of Fame times that probe a rider's fastest results
    /// skip excluded periods without reading the table. One index per migration: a migration Job stopped at its deadline
    /// keeps the indexes it finished (<see cref="IndexReplacement"/>).
    /// </summary>
    public partial class LeaderboardExclusionRiderBestIndex : Migration
    {
        private const string Name = "ix_statistics_entry_rider_best";
        private const string Columns = "(statistics_item_key, stats_profile_user_id, facility_key, duration, time_end, id)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            IndexReplacement.Replace(migrationBuilder, Name, $"{Columns} INCLUDE (derny_paced, leaderboard_exclusion) WHERE is_valid");

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            IndexReplacement.Replace(migrationBuilder, Name, $"{Columns} INCLUDE (derny_paced) WHERE is_valid");
    }
}

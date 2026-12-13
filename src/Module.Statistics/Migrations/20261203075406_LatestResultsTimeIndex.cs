using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// The info screen's latest results read an item at a facility without a configuration, which the
    /// (facility, item, configuration, time) index could not return in time order: every entry of the item was
    /// sorted to find the newest. (facility, item, time) with the configuration included serves both that read and
    /// the per-configuration public results pages. The new index is built before the old one is dropped, so both
    /// releases keep an index during a rollout. Concurrent builds run outside a transaction and are re-runnable.
    /// </summary>
    public partial class LatestResultsTimeIndex : Migration
    {
        private const string FacilityItemTime = "ix_statistics_entry_facility_item_time_end_id";
        private const string FacilityItemConfigTime = "ix_statistics_entry_facility_item_config_time_end_id";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{FacilityItemTime};", suppressTransaction: true);
            migrationBuilder.Sql(
                $"CREATE INDEX CONCURRENTLY {FacilityItemTime} ON statistics.statistics_entry " +
                "(facility_key, statistics_item_key, time_end DESC, id DESC) INCLUDE (statistics_item_config_key);",
                suppressTransaction: true);
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{FacilityItemConfigTime};", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{FacilityItemConfigTime};", suppressTransaction: true);
            migrationBuilder.Sql(
                $"CREATE INDEX CONCURRENTLY {FacilityItemConfigTime} ON statistics.statistics_entry " +
                "(facility_key, statistics_item_key, statistics_item_config_key, time_end DESC, id DESC);",
                suppressTransaction: true);
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{FacilityItemTime};", suppressTransaction: true);
        }
    }
}

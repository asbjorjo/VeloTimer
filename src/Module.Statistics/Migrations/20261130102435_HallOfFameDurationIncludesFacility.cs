using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class HallOfFameDurationIncludesFacility : Migration
    {
        // The replacement is built under a temporary name and swapped in, so Hall of Fame keeps an index
        // while it builds. Concurrent builds run outside a transaction; every step tolerates a re-run from
        // any interrupted state (temporary index built, INVALID or missing; old index present or gone).
        private const string Name = "ix_statistics_entry_hall_of_fame_duration";
        private const string Columns = "(statistics_item_id, stats_profile_user_id, duration, time_end, id)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            Replace(migrationBuilder, "INCLUDE (distance_metres, facility_id)");

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            Replace(migrationBuilder, "INCLUDE (distance_metres)");

        private static void Replace(MigrationBuilder migrationBuilder, string include)
        {
            const string temporary = Name + "_next";
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{temporary};", suppressTransaction: true);
            migrationBuilder.Sql(
                $"CREATE INDEX CONCURRENTLY {temporary} ON statistics.statistics_entry {Columns} {include} WHERE is_valid;",
                suppressTransaction: true);
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{Name};", suppressTransaction: true);
            migrationBuilder.Sql($"ALTER INDEX statistics.{temporary} RENAME TO {Name};", suppressTransaction: true);
        }
    }
}

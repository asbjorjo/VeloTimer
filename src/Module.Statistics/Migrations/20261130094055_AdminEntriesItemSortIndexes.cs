using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class AdminEntriesItemSortIndexes : Migration
    {
        // Concurrent builds run outside a transaction, so an interrupted run can leave an index
        // built, INVALID or missing without recording the migration. Drop-if-exists then build
        // keeps every re-run convergent.

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Rebuild(migrationBuilder, "ix_statistics_entry_item_duration_id", "(statistics_item_id, duration, id)");
            Rebuild(migrationBuilder, "ix_statistics_entry_item_speed_id", "(statistics_item_id, speed, id)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Drop(migrationBuilder, "ix_statistics_entry_item_duration_id");
            Drop(migrationBuilder, "ix_statistics_entry_item_speed_id");
        }

        private static void Rebuild(MigrationBuilder migrationBuilder, string name, string columns)
        {
            Drop(migrationBuilder, name);
            migrationBuilder.Sql(
                $"CREATE INDEX CONCURRENTLY {name} ON statistics.statistics_entry {columns};",
                suppressTransaction: true);
        }

        private static void Drop(MigrationBuilder migrationBuilder, string name) =>
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{name};", suppressTransaction: true);
    }
}

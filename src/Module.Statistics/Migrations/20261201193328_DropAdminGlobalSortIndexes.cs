using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// Admin duration and speed sorts now require an item filter, so the global (duration, id) and (speed, id) indexes
    /// have no reader; (statistics_item_id, id) had none either (item-first sort indexes serve item filters and the
    /// item foreign key). Concurrent drops and builds run outside a transaction and are re-runnable.
    /// </summary>
    public partial class DropAdminGlobalSortIndexes : Migration
    {
        private static readonly (string Name, string Columns)[] Indexes =
        [
            ("ix_statistics_entry_duration_id", "(duration, id)"),
            ("ix_statistics_entry_speed_id", "(speed, id)"),
            ("ix_statistics_entry_statistics_item_id_id", "(statistics_item_id, id)"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (name, _) in Indexes)
                migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{name};", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (name, columns) in Indexes)
            {
                migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{name};", suppressTransaction: true);
                migrationBuilder.Sql($"CREATE INDEX CONCURRENTLY {name} ON statistics.statistics_entry {columns};",
                    suppressTransaction: true);
            }
        }
    }
}

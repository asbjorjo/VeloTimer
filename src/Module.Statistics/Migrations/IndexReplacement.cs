using Microsoft.EntityFrameworkCore.Migrations;

namespace VeloTime.Module.Statistics.Migrations;

/// <summary>
/// Replaces an index on <c>statistics.statistics_entry</c> without ever leaving readers without a valid one, also when a
/// migration Job stops at its deadline between or inside the steps and runs again. The new index is built as
/// <c>_next</c>, both names change in one transaction, and only then the old index is dropped: dropping concurrently marks
/// an index invalid before it waits for open transactions, so it must not hold the name readers and retries rely on.
/// </summary>
internal static class IndexReplacement
{
    internal static void Replace(MigrationBuilder migrationBuilder, string name, string definition)
    {
        string next = name + "_next", old = name + "_old";
        // Left by an interrupted run: an unfinished build, or a replaced index still waiting to be dropped.
        Drop(migrationBuilder, next);
        Drop(migrationBuilder, old);
        migrationBuilder.Sql($"CREATE INDEX CONCURRENTLY {next} ON statistics.statistics_entry {definition};", suppressTransaction: true);
        migrationBuilder.Sql($"""
            DO $$ BEGIN
                ALTER INDEX IF EXISTS statistics.{name} RENAME TO {old};
                ALTER INDEX statistics.{next} RENAME TO {name};
            END $$;
            """, suppressTransaction: true);
        Drop(migrationBuilder, old);
    }

    private static void Drop(MigrationBuilder migrationBuilder, string index) =>
        migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{index};", suppressTransaction: true);
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// Probes that skip derny-paced times stay cheap: <c>ix_statistics_entry_rider_best</c> includes derny_paced so the
    /// filter reads the index tuple (index-only, no heap fetch per skipped time), and the Hall of Fame-only speed index
    /// leaves derny-paced times out. Each replacement is built under a temporary name and swapped in, so readers keep an
    /// index while it builds. Concurrent builds run outside a transaction; every step tolerates a re-run from any
    /// interrupted state (#227, #229).
    /// </summary>
    public partial class DernyPacedProbeIndexes : Migration
    {
        private const string RiderBest = "ix_statistics_entry_rider_best";
        private const string RiderBestColumns = "(statistics_item_key, stats_profile_user_id, facility_key, duration, time_end, id)";
        private const string Speed = "ix_statistics_entry_hall_of_fame_speed";
        private const string SpeedColumns = "(statistics_item_key, stats_profile_user_id, speed DESC, time_end, id)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Replace(migrationBuilder, RiderBest, $"{RiderBestColumns} INCLUDE (derny_paced) WHERE is_valid");
            Replace(migrationBuilder, Speed, $"{SpeedColumns} WHERE is_valid AND NOT derny_paced");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Replace(migrationBuilder, RiderBest, $"{RiderBestColumns} WHERE is_valid");
            Replace(migrationBuilder, Speed, $"{SpeedColumns} WHERE is_valid");
        }

        private static void Replace(MigrationBuilder migrationBuilder, string name, string definition)
        {
            var temporary = name + "_next";
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{temporary};", suppressTransaction: true);
            migrationBuilder.Sql($"CREATE INDEX CONCURRENTLY {temporary} ON statistics.statistics_entry {definition};",
                suppressTransaction: true);
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS statistics.{name};", suppressTransaction: true);
            migrationBuilder.Sql($"ALTER INDEX statistics.{temporary} RENAME TO {name};", suppressTransaction: true);
        }
    }
}

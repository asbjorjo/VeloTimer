using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using VeloTime.Module.Statistics.Storage;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <summary>
    /// Phase 3 of the statistics data model plan: derived rows (entries, samples, rollups, reviews) store compact integer
    /// keys for item, configuration, version and facility instead of UUIDs. Derived data is deleted and a full-history
    /// recompute is queued (alpha: no in-place conversion), except manually invalidated entries and manual decision
    /// reviews, which are converted so the recompute carries the decisions over.
    /// </summary>
    public partial class StatisticsIntegerKeys : Migration
    {
        private const string EntryColumns = """
            id, time_start, time_end, transponder_id, stats_profile_user_id, duration, speed, distance_metres, session_id,
            required_course_points_satisfied, is_valid, invalid_reason, manual_invalidation_changed_by_user_id,
            manual_invalidation_changed_at_utc, manual_invalidation_note
            """;

        private const string ReviewColumns = """
            id, entry_id, outcome, transponder_id, time_start, time_end, duration, distance_metres, changed_by_user_id,
            changed_at_utc, note, created_at_utc
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Under the entry write lock: drop the rollup triggers, set aside what must survive, empty the derived tables.
            migrationBuilder.Sql(StatisticsEntryTotals.LockSql);
            migrationBuilder.Sql(StatisticsEntryHours.UninstallSql);
            migrationBuilder.Sql(StatisticsEntryTotals.UninstallSql);
            migrationBuilder.Sql("""
                DROP TABLE IF EXISTS statistics.integer_keys_manual_entry;
                DROP TABLE IF EXISTS statistics.integer_keys_review;
                CREATE TABLE statistics.integer_keys_manual_entry AS
                    SELECT * FROM statistics.statistics_entry WHERE invalid_reason = 5;
                CREATE TABLE statistics.integer_keys_review AS SELECT * FROM statistics.manual_decision_review;
                TRUNCATE statistics.statistics_entry, statistics.sample, statistics.riding_session,
                    statistics.statistics_entry_hour, statistics.statistics_entry_total, statistics.manual_decision_review;
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_statistics_entry_statistics_item_config_statistics_item_con",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropForeignKey(
                name: "fk_statistics_entry_statistics_item_statistics_item_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropPrimaryKey(
                name: "pk_statistics_entry_total",
                schema: "statistics",
                table: "statistics_entry_total");

            migrationBuilder.DropPrimaryKey(
                name: "pk_statistics_entry_hour",
                schema: "statistics",
                table: "statistics_entry_hour");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_hour_item_hour",
                schema: "statistics",
                table: "statistics_entry_hour");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_facility_item_config_time_end_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_hall_of_fame_speed",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_item_duration_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_item_speed_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_rider_best",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_statistics_item_config_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_statistics_item_id_transponder_id_time_sta",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_time_end_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_sample_transponder_facility_attempt",
                schema: "statistics",
                table: "sample");

            migrationBuilder.DropColumn(
                name: "statistics_item_id",
                schema: "statistics",
                table: "statistics_entry_total");

            migrationBuilder.DropColumn(
                name: "facility_id",
                schema: "statistics",
                table: "statistics_entry_total");

            migrationBuilder.DropColumn(
                name: "statistics_item_id",
                schema: "statistics",
                table: "statistics_entry_hour");

            migrationBuilder.DropColumn(
                name: "facility_id",
                schema: "statistics",
                table: "statistics_entry_hour");

            migrationBuilder.DropColumn(
                name: "facility_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropColumn(
                name: "statistics_config_version_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropColumn(
                name: "statistics_item_config_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropColumn(
                name: "statistics_item_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropColumn(
                name: "facility_id",
                schema: "statistics",
                table: "sample");

            migrationBuilder.DropColumn(
                name: "facility_id",
                schema: "statistics",
                table: "manual_decision_review");

            migrationBuilder.DropColumn(
                name: "statistics_item_config_id",
                schema: "statistics",
                table: "manual_decision_review");

            migrationBuilder.DropColumn(
                name: "statistics_item_id",
                schema: "statistics",
                table: "manual_decision_review");

            migrationBuilder.AddColumn<int>(
                name: "key",
                schema: "statistics",
                table: "statistics_item_config",
                type: "integer",
                nullable: false,
                defaultValue: 0)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            migrationBuilder.AddColumn<int>(
                name: "key",
                schema: "statistics",
                table: "statistics_item",
                type: "integer",
                nullable: false,
                defaultValue: 0)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            migrationBuilder.AddColumn<int>(
                name: "statistics_item_key",
                schema: "statistics",
                table: "statistics_entry_total",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<short>(
                name: "facility_key",
                schema: "statistics",
                table: "statistics_entry_total",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<int>(
                name: "statistics_item_key",
                schema: "statistics",
                table: "statistics_entry_hour",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<short>(
                name: "facility_key",
                schema: "statistics",
                table: "statistics_entry_hour",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "facility_key",
                schema: "statistics",
                table: "statistics_entry",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<int>(
                name: "statistics_config_version_key",
                schema: "statistics",
                table: "statistics_entry",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "statistics_item_config_key",
                schema: "statistics",
                table: "statistics_entry",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "statistics_item_key",
                schema: "statistics",
                table: "statistics_entry",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "key",
                schema: "statistics",
                table: "statistics_config_version",
                type: "integer",
                nullable: false,
                defaultValue: 0)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            migrationBuilder.AddColumn<short>(
                name: "facility_key",
                schema: "statistics",
                table: "sample",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "facility_key",
                schema: "statistics",
                table: "manual_decision_review",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<int>(
                name: "statistics_item_config_key",
                schema: "statistics",
                table: "manual_decision_review",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "statistics_item_key",
                schema: "statistics",
                table: "manual_decision_review",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_statistics_item_config_key",
                schema: "statistics",
                table: "statistics_item_config",
                column: "key");

            migrationBuilder.AddUniqueConstraint(
                name: "ak_statistics_item_key",
                schema: "statistics",
                table: "statistics_item",
                column: "key");

            migrationBuilder.AddPrimaryKey(
                name: "pk_statistics_entry_total",
                schema: "statistics",
                table: "statistics_entry_total",
                columns: new[] { "statistics_item_key", "stats_profile_user_id", "facility_key" });

            migrationBuilder.AddPrimaryKey(
                name: "pk_statistics_entry_hour",
                schema: "statistics",
                table: "statistics_entry_hour",
                columns: new[] { "statistics_item_key", "facility_key", "hour_start", "stats_profile_user_id" });

            migrationBuilder.AddUniqueConstraint(
                name: "ak_statistics_config_version_key",
                schema: "statistics",
                table: "statistics_config_version",
                column: "key");

            migrationBuilder.CreateTable(
                name: "statistics_facility",
                schema: "statistics",
                columns: table => new
                {
                    key = table.Column<short>(type: "smallint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_statistics_facility", x => x.key);
                });

            // Convert what was set aside, reinstall the rollup triggers on the key columns (nothing valid was kept, so the
            // rollups start empty) and rebuild everything else from the passing facts.
            migrationBuilder.Sql($"""
                INSERT INTO statistics.statistics_facility (id)
                SELECT facility_id FROM statistics.integer_keys_manual_entry
                UNION SELECT facility_id FROM statistics.integer_keys_review
                ORDER BY 1;
                INSERT INTO statistics.statistics_entry ({EntryColumns}, statistics_item_key, statistics_item_config_key,
                    statistics_config_version_key, facility_key)
                SELECT {Prefixed("m", EntryColumns)}, i.key, c.key, coalesce(v.key, 0), f.key
                FROM statistics.integer_keys_manual_entry m
                JOIN statistics.statistics_item i ON i.id = m.statistics_item_id
                JOIN statistics.statistics_item_config c ON c.id = m.statistics_item_config_id
                JOIN statistics.statistics_facility f ON f.id = m.facility_id
                LEFT JOIN statistics.statistics_config_version v ON v.id = m.statistics_config_version_id;
                INSERT INTO statistics.manual_decision_review ({ReviewColumns}, statistics_item_key, statistics_item_config_key,
                    facility_key)
                SELECT {Prefixed("r", ReviewColumns)}, coalesce(i.key, 0), coalesce(c.key, 0), f.key
                FROM statistics.integer_keys_review r
                JOIN statistics.statistics_facility f ON f.id = r.facility_id
                LEFT JOIN statistics.statistics_item i ON i.id = r.statistics_item_id
                LEFT JOIN statistics.statistics_item_config c ON c.id = r.statistics_item_config_id;
                DROP TABLE statistics.integer_keys_manual_entry;
                DROP TABLE statistics.integer_keys_review;
                """);
            migrationBuilder.Sql(StatisticsEntryTotals.LockSql);
            migrationBuilder.Sql(StatisticsEntryTotals.InstallSql);
            migrationBuilder.Sql(StatisticsEntryTotals.RebuildSql);
            migrationBuilder.Sql(StatisticsEntryHours.InstallSql);
            migrationBuilder.Sql(StatisticsEntryHours.RebuildSql);
            migrationBuilder.Sql("""
                INSERT INTO statistics.recompute_request (reason, created_at_utc, attempts)
                SELECT 'Definition', now() AT TIME ZONE 'UTC', 0
                WHERE EXISTS (SELECT 1 FROM statistics.passing_fact);
                """);

            // The tables are empty (or nearly), so the indexes are built in the transaction rather than concurrently.
            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_hour_item_hour",
                schema: "statistics",
                table: "statistics_entry_hour",
                columns: new[] { "statistics_item_key", "hour_start" });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_config",
                schema: "statistics",
                table: "statistics_entry",
                column: "statistics_item_config_key");

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_facility_item_config_time_end_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "facility_key", "statistics_item_key", "statistics_item_config_key", "time_end", "id" },
                descending: new[] { false, false, false, true, true });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_hall_of_fame_speed",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_key", "stats_profile_user_id", "speed", "time_end", "id" },
                descending: new[] { false, false, true, false, false },
                filter: "is_valid");

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_item_duration_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_key", "duration", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_item_speed_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_key", "speed", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_item_transponder_time",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_key", "transponder_id", "time_start", "time_end" });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_rider_best",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_key", "stats_profile_user_id", "facility_key", "duration", "time_end", "id" },
                filter: "is_valid");

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_time_end_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "time_end", "id" })
                .Annotation("Npgsql:IndexInclude", new[] { "is_valid", "statistics_item_key", "stats_profile_user_id", "duration", "speed", "facility_key" });

            migrationBuilder.CreateIndex(
                name: "ix_sample_transponder_facility_attempt",
                schema: "statistics",
                table: "sample",
                columns: new[] { "transponder_id", "facility_key", "time_end", "time_start" });

            migrationBuilder.CreateIndex(
                name: "ux_statistics_facility_id",
                schema: "statistics",
                table: "statistics_facility",
                column: "id",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_statistics_entry_statistics_facility_facility_key",
                schema: "statistics",
                table: "statistics_entry",
                column: "facility_key",
                principalSchema: "statistics",
                principalTable: "statistics_facility",
                principalColumn: "key",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_statistics_entry_statistics_item_config_statistics_item_con",
                schema: "statistics",
                table: "statistics_entry",
                column: "statistics_item_config_key",
                principalSchema: "statistics",
                principalTable: "statistics_item_config",
                principalColumn: "key",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_statistics_entry_statistics_item_statistics_item_key",
                schema: "statistics",
                table: "statistics_entry",
                column: "statistics_item_key",
                principalSchema: "statistics",
                principalTable: "statistics_item",
                principalColumn: "key");
        }

        private static string Prefixed(string alias, string columns) =>
            string.Join(", ", columns.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(column => $"{alias}.{column}"));

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Alpha: no data-preserving downgrade. Derived rows are emptied and rebuilt by a full recompute; the old
            // triggers come back at the end.
            migrationBuilder.Sql(StatisticsEntryTotals.LockSql);
            migrationBuilder.Sql(StatisticsEntryHours.UninstallSql);
            migrationBuilder.Sql(StatisticsEntryTotals.UninstallSql);
            migrationBuilder.Sql("""
                TRUNCATE statistics.statistics_entry, statistics.sample, statistics.riding_session,
                    statistics.statistics_entry_hour, statistics.statistics_entry_total, statistics.manual_decision_review;
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_statistics_entry_statistics_facility_facility_key",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropForeignKey(
                name: "fk_statistics_entry_statistics_item_config_statistics_item_con",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropForeignKey(
                name: "fk_statistics_entry_statistics_item_statistics_item_key",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropTable(
                name: "statistics_facility",
                schema: "statistics");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_statistics_item_config_key",
                schema: "statistics",
                table: "statistics_item_config");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_statistics_item_key",
                schema: "statistics",
                table: "statistics_item");

            migrationBuilder.DropPrimaryKey(
                name: "pk_statistics_entry_total",
                schema: "statistics",
                table: "statistics_entry_total");

            migrationBuilder.DropPrimaryKey(
                name: "pk_statistics_entry_hour",
                schema: "statistics",
                table: "statistics_entry_hour");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_hour_item_hour",
                schema: "statistics",
                table: "statistics_entry_hour");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_config",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_facility_item_config_time_end_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_hall_of_fame_speed",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_item_duration_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_item_speed_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_item_transponder_time",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_rider_best",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropIndex(
                name: "ix_statistics_entry_time_end_id",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_statistics_config_version_key",
                schema: "statistics",
                table: "statistics_config_version");

            migrationBuilder.DropIndex(
                name: "ix_sample_transponder_facility_attempt",
                schema: "statistics",
                table: "sample");

            migrationBuilder.DropColumn(
                name: "key",
                schema: "statistics",
                table: "statistics_item_config");

            migrationBuilder.DropColumn(
                name: "key",
                schema: "statistics",
                table: "statistics_item");

            migrationBuilder.DropColumn(
                name: "statistics_item_key",
                schema: "statistics",
                table: "statistics_entry_total");

            migrationBuilder.DropColumn(
                name: "facility_key",
                schema: "statistics",
                table: "statistics_entry_total");

            migrationBuilder.DropColumn(
                name: "statistics_item_key",
                schema: "statistics",
                table: "statistics_entry_hour");

            migrationBuilder.DropColumn(
                name: "facility_key",
                schema: "statistics",
                table: "statistics_entry_hour");

            migrationBuilder.DropColumn(
                name: "facility_key",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropColumn(
                name: "statistics_config_version_key",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropColumn(
                name: "statistics_item_config_key",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropColumn(
                name: "statistics_item_key",
                schema: "statistics",
                table: "statistics_entry");

            migrationBuilder.DropColumn(
                name: "key",
                schema: "statistics",
                table: "statistics_config_version");

            migrationBuilder.DropColumn(
                name: "facility_key",
                schema: "statistics",
                table: "sample");

            migrationBuilder.DropColumn(
                name: "facility_key",
                schema: "statistics",
                table: "manual_decision_review");

            migrationBuilder.DropColumn(
                name: "statistics_item_config_key",
                schema: "statistics",
                table: "manual_decision_review");

            migrationBuilder.DropColumn(
                name: "statistics_item_key",
                schema: "statistics",
                table: "manual_decision_review");

            migrationBuilder.AddColumn<Guid>(
                name: "statistics_item_id",
                schema: "statistics",
                table: "statistics_entry_total",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "facility_id",
                schema: "statistics",
                table: "statistics_entry_total",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "statistics_item_id",
                schema: "statistics",
                table: "statistics_entry_hour",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "facility_id",
                schema: "statistics",
                table: "statistics_entry_hour",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "facility_id",
                schema: "statistics",
                table: "statistics_entry",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "statistics_config_version_id",
                schema: "statistics",
                table: "statistics_entry",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "statistics_item_config_id",
                schema: "statistics",
                table: "statistics_entry",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "statistics_item_id",
                schema: "statistics",
                table: "statistics_entry",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "facility_id",
                schema: "statistics",
                table: "sample",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "facility_id",
                schema: "statistics",
                table: "manual_decision_review",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "statistics_item_config_id",
                schema: "statistics",
                table: "manual_decision_review",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "statistics_item_id",
                schema: "statistics",
                table: "manual_decision_review",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddPrimaryKey(
                name: "pk_statistics_entry_total",
                schema: "statistics",
                table: "statistics_entry_total",
                columns: new[] { "statistics_item_id", "stats_profile_user_id", "facility_id" });

            migrationBuilder.AddPrimaryKey(
                name: "pk_statistics_entry_hour",
                schema: "statistics",
                table: "statistics_entry_hour",
                columns: new[] { "statistics_item_id", "facility_id", "hour_start", "stats_profile_user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_hour_item_hour",
                schema: "statistics",
                table: "statistics_entry_hour",
                columns: new[] { "statistics_item_id", "hour_start" });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_facility_item_config_time_end_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "facility_id", "statistics_item_id", "statistics_item_config_id", "time_end", "id" },
                descending: new[] { false, false, false, true, true })
                .Annotation("Npgsql:CreatedConcurrently", true);

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_hall_of_fame_speed",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_id", "stats_profile_user_id", "speed", "time_end", "id" },
                descending: new[] { false, false, true, false, false },
                filter: "is_valid")
                .Annotation("Npgsql:CreatedConcurrently", true);

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_item_duration_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_id", "duration", "id" })
                .Annotation("Npgsql:CreatedConcurrently", true);

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_item_speed_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_id", "speed", "id" })
                .Annotation("Npgsql:CreatedConcurrently", true);

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_rider_best",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_id", "stats_profile_user_id", "facility_id", "duration", "time_end", "id" },
                filter: "is_valid")
                .Annotation("Npgsql:CreatedConcurrently", true);

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_statistics_item_config_id",
                schema: "statistics",
                table: "statistics_entry",
                column: "statistics_item_config_id");

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_statistics_item_id_transponder_id_time_sta",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "statistics_item_id", "transponder_id", "time_start", "time_end" });

            migrationBuilder.CreateIndex(
                name: "ix_statistics_entry_time_end_id",
                schema: "statistics",
                table: "statistics_entry",
                columns: new[] { "time_end", "id" })
                .Annotation("Npgsql:CreatedConcurrently", true)
                .Annotation("Npgsql:IndexInclude", new[] { "is_valid", "statistics_item_id", "stats_profile_user_id", "duration", "speed", "facility_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sample_transponder_facility_attempt",
                schema: "statistics",
                table: "sample",
                columns: new[] { "transponder_id", "facility_id", "time_end", "time_start" });

            migrationBuilder.AddForeignKey(
                name: "fk_statistics_entry_statistics_item_config_statistics_item_con",
                schema: "statistics",
                table: "statistics_entry",
                column: "statistics_item_config_id",
                principalSchema: "statistics",
                principalTable: "statistics_item_config",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_statistics_entry_statistics_item_statistics_item_id",
                schema: "statistics",
                table: "statistics_entry",
                column: "statistics_item_id",
                principalSchema: "statistics",
                principalTable: "statistics_item",
                principalColumn: "id");

            migrationBuilder.Sql(StatisticsEntryTotals.LockSql);
            migrationBuilder.Sql(StatisticsEntryTotalsV1.InstallSql);
            migrationBuilder.Sql(StatisticsEntryHoursDeltaV1.InstallSql);
            migrationBuilder.Sql("""
                INSERT INTO statistics.recompute_request (reason, created_at_utc, attempts)
                SELECT 'Definition', now() AT TIME ZONE 'UTC', 0
                WHERE EXISTS (SELECT 1 FROM statistics.passing_fact);
                """);
        }
    }
}

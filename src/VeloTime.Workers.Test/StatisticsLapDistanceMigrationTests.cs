using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Workers.Test;

public sealed partial class StatisticsValidityPostgreSqlTests
{
    private const string LapDistanceStorageMigration = "20261118121122_statistics_lap_distance_storage";
    private const string LapDistanceActivationMigration = "20261118125831_statistics_lap_distance_activation";

    // Activation intentionally has no safe Down. Historical migration tests must start
    // from a fresh, fixture-owned database, rather than trying to cross that boundary.
    private async Task RecreateAtMigrationAsync(string target)
    {
        await using var db = Db();
        await db.Database.EnsureDeletedAsync();
        await db.GetService<IMigrator>().MigrateAsync(target);
    }

    [PostgreSqlStatisticsFact]
    public async Task LapDistanceActivationOnEmptyInstallLeavesItemsEmpty()
    {
        await using var db = Db();
        Assert.Contains(LapDistanceActivationMigration, await db.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Empty(await db.Set<StatisticsItem>().ToListAsync());
    }

    [PostgreSqlStatisticsFact]
    public async Task LapDistanceActivationBackfillsAtomicallyAndRefusesLossyRollback()
    {
        await RecreateAtMigrationAsync(LapDistanceStorageMigration);
        // The current model maps columns from later migrations, so this historical schema is read and written in SQL.
        var lap = Guid.NewGuid();
        var lapConfig = Guid.NewGuid();
        var other = Guid.NewGuid();
        var otherConfig = Guid.NewGuid();
        var lapPoint = Guid.NewGuid();
        var rider = Guid.NewGuid();
        var facility = Guid.NewGuid();
        await using var db = Db();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO statistics.statistics_item (id, name, description, distance) VALUES ({lap}, 'Lap', '', 333);
            INSERT INTO statistics.statistics_item (id, name, description, distance) VALUES ({other}, 'Pursuit', '', 500);
            INSERT INTO statistics.statistics_item_config (id, statistics_item_id, discriminator, course_point_start, course_point_end)
            VALUES ({lapConfig}, {lap}, 'SimpleStatisticsItemConfig', {lapPoint}, {lapPoint}),
                   ({otherConfig}, {other}, 'SimpleStatisticsItemConfig', {Guid.NewGuid()}, {Guid.NewGuid()});
            """);
        // Wrong legacy speed and invalid existing snapshot verify atomic backfill.
        var gap = await MigrationEntryAsync(lap, lapConfig, 1, null, 91);
        var snapshotted = await MigrationEntryAsync(lap, lapConfig, 2, -1, 17);
        var untouched = await MigrationEntryAsync(other, otherConfig, 3, null, 43);
        var migrator = db.GetService<IMigrator>();

        var refusal = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(LapDistanceActivationMigration));
        Assert.Contains("entry without a positive finite distance snapshot", refusal.MessageText);
        await AssertUnactivatedAsync(); // In particular, the null gap row was NOT partially backfilled.

        await db.Database.ExecuteSqlAsync($"UPDATE statistics.statistics_entry SET distance_metres = {400d} WHERE id = {snapshotted}");
        // Stop at activation: the later replay-safe recompute migration deletes all derived entries.
        await migrator.MigrateAsync(LapDistanceActivationMigration);
        await migrator.MigrateAsync(LapDistanceActivationMigration); // Reapplication must not rewrite preserved snapshots.
        Assert.Equal(((int)StatisticsDistanceMode.CourseLayout, 0f), await ItemAsync(lap));
        await AssertRowsAsync(333, 333 / 10d, 400);
        Assert.Contains(LapDistanceActivationMigration, await db.Database.GetAppliedMigrationsAsync());

        refusal = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(LapDistanceStorageMigration));
        Assert.Contains("cannot be safely rolled back", refusal.MessageText);
        Assert.Contains(LapDistanceActivationMigration, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(((int)StatisticsDistanceMode.CourseLayout, 0f), await ItemAsync(lap));
        await AssertRowsAsync(333, 333 / 10d, 400);

        async Task<Guid> MigrationEntryAsync(Guid item, Guid config, int index, double? distance, double speed)
        {
            var id = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO statistics.statistics_entry (id, statistics_item_id, statistics_item_config_id, transponder_id,
                    facility_id, time_start, time_end, duration, speed, distance_metres)
                VALUES ({id}, {item}, {config}, {rider}, {facility}, {Start.AddSeconds(index * 10)},
                    {Start.AddSeconds(index * 10 + 10)}, {TimeSpan.FromSeconds(10)}, {speed}, {distance})
                """);
            return id;
        }

        async Task<(int Mode, float Distance)> ItemAsync(Guid id)
        {
            await using var raw = new NpgsqlConnection(connection);
            await raw.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT distance_mode, distance FROM statistics.statistics_item WHERE id = @id", raw);
            command.Parameters.AddWithValue("id", id);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return (reader.GetInt32(0), reader.GetFloat(1));
        }

        async Task AssertUnactivatedAsync()
        {
            Assert.DoesNotContain(LapDistanceActivationMigration, await db.Database.GetAppliedMigrationsAsync());
            Assert.Equal(((int)StatisticsDistanceMode.Fixed, 333f), await ItemAsync(lap));
            await AssertRowsAsync(null, 91, -1);
        }

        async Task AssertRowsAsync(double? gapDistance, double gapSpeed, double snapshotDistance)
        {
            var rows = new Dictionary<Guid, (double? Distance, double Speed, DateTime TimeStart, DateTime TimeEnd,
                TimeSpan Duration, bool IsValid, Guid Transponder, Guid Facility, Guid Config)>();
            await using (var raw = new NpgsqlConnection(connection))
            {
                await raw.OpenAsync();
                await using var command = new NpgsqlCommand("""
                    SELECT id, distance_metres, speed, time_start, time_end, duration, is_valid, invalid_reason,
                           transponder_id, facility_id, statistics_item_config_id
                    FROM statistics.statistics_entry
                    """, raw);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Assert.True(reader.IsDBNull(7));
                    rows[reader.GetGuid(0)] = (reader.IsDBNull(1) ? null : reader.GetDouble(1), reader.GetDouble(2),
                        reader.GetDateTime(3), reader.GetDateTime(4), reader.GetFieldValue<TimeSpan>(5), reader.GetBoolean(6),
                        reader.GetGuid(8), reader.GetGuid(9), reader.GetGuid(10));
                }
            }
            Assert.Equal(3, rows.Count);
            Assert.Equal(gapDistance, rows[gap].Distance);
            Assert.Equal(gapSpeed, rows[gap].Speed);
            Assert.Equal(snapshotDistance, rows[snapshotted].Distance);
            Assert.Equal(17, rows[snapshotted].Speed);
            Assert.Null(rows[untouched].Distance);
            Assert.Equal(43, rows[untouched].Speed);
            Assert.Equal(((int)StatisticsDistanceMode.Fixed, 500f), await ItemAsync(other));
            foreach (var (id, index, config) in new[] { (gap, 1, lapConfig), (snapshotted, 2, lapConfig), (untouched, 3, otherConfig) })
            {
                var stored = rows[id];
                Assert.Equal((Start.AddSeconds(index * 10), Start.AddSeconds(index * 10 + 10), TimeSpan.FromSeconds(10), true,
                    rider, facility, config),
                    (stored.TimeStart, stored.TimeEnd, stored.Duration, stored.IsValid, stored.Transponder, stored.Facility, stored.Config));
                Assert.Equal(DateTimeKind.Utc, stored.TimeStart.Kind);
                Assert.Equal(DateTimeKind.Utc, stored.TimeEnd.Kind);
            }
        }
    }
}

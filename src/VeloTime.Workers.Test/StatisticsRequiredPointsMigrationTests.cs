using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Workers.Test;

public sealed partial class StatisticsValidityPostgreSqlTests
{
    [PostgreSqlStatisticsFact]
    public async Task RequiredCoursePointsMigrationPreservesLegacyRowsAndGuardsLossyDowngrade()
    {
        const string previousMigration = "20261104085927_statistics_remove_contributor_lineage";
        await RecreateAtMigrationAsync(previousMigration);
        // The current model maps columns from later migrations, so this historical schema is read and written in SQL.
        await using var db = Db();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previousMigration);

        var itemId = Guid.NewGuid();
        var configId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        var startPoint = Guid.NewGuid();
        var endPoint = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO statistics.statistics_item (id, name, description, distance)
            VALUES ({itemId}, $$Legacy$$, $$ $$, 100);
            INSERT INTO statistics.statistics_item_config
                (id, statistics_item_id, discriminator, course_point_start, course_point_end)
            VALUES ({configId}, {itemId}, $$SimpleStatisticsItemConfig$$, {startPoint}, {endPoint});
            INSERT INTO statistics.statistics_entry
                (id, statistics_item_id, statistics_item_config_id, transponder_id, facility_id,
                 time_start, time_end, duration, speed)
            VALUES ({entryId}, {itemId}, {configId}, {Guid.NewGuid()}, {Guid.NewGuid()},
                    {Start}, {Start.AddMinutes(1)}, {TimeSpan.FromMinutes(1)}, {100d / 60});
            """);

        await migrator.MigrateAsync(LapDistanceStorageMigration);
        var config = await ConfigAsync();
        var entry = await EntryAsync();
        Assert.Null(config.Layout);
        Assert.Empty(config.Points);
        Assert.True(entry.Satisfied);
        Assert.True(entry.IsValid);
        Assert.Equal(Start, entry.TimeStart);
        Assert.Equal(Start.AddMinutes(1), entry.TimeEnd);
        Assert.Null(entry.InvalidReason);

        var layoutId = Guid.NewGuid();
        var firstRequiredPoint = Guid.NewGuid();
        var secondRequiredPoint = Guid.NewGuid();
        await SetRequiredAsync(layoutId, [firstRequiredPoint, secondRequiredPoint]);
        config = await ConfigAsync();
        Assert.Equal(layoutId, config.Layout);
        Assert.Equal(new[] { firstRequiredPoint, secondRequiredPoint }, config.Points);

        var invalidReason = (int)StatisticsEntryInvalidReason.BelowMinimumDuration;
        var unsupportedReason = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlAsync($"""
                UPDATE statistics.statistics_entry
                SET is_valid = FALSE, invalid_reason = 5
                WHERE id = {entryId}
                """));
        Assert.Equal("ck_statistics_entry_validity", unsupportedReason.ConstraintName);

        await SetRequiredAsync(null, []);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE statistics.statistics_entry
            SET is_valid = FALSE, invalid_reason = {invalidReason}, required_course_points_satisfied = FALSE
            WHERE id = {entryId}
            """);
        var guard = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previousMigration));
        Assert.Contains("Cannot downgrade required course points", guard.MessageText);
        // EF commits each successful Down migration separately. Restore the later schema
        // before querying with the current model after the guarded downgrade fails.
        await migrator.MigrateAsync(LapDistanceStorageMigration);
        entry = await EntryAsync();
        Assert.False(entry.Satisfied);
        Assert.Equal(invalidReason, entry.InvalidReason);

        await SetRequiredAsync(layoutId, [firstRequiredPoint]);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE statistics.statistics_entry
            SET is_valid = TRUE, invalid_reason = NULL, required_course_points_satisfied = TRUE
            WHERE id = {entryId}
            """);
        guard = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previousMigration));
        Assert.Contains("Cannot downgrade required course points", guard.MessageText);
        await migrator.MigrateAsync(LapDistanceStorageMigration);

        await SetRequiredAsync(null, []);
        await migrator.MigrateAsync(previousMigration);
        var legacyConstraint = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlAsync($"""
                UPDATE statistics.statistics_entry
                SET is_valid = FALSE, invalid_reason = 4
                WHERE id = {entryId}
                """));
        Assert.Equal("ck_statistics_entry_validity", legacyConstraint.ConstraintName);

        await migrator.MigrateAsync(LapDistanceStorageMigration);
        config = await ConfigAsync();
        entry = await EntryAsync();
        Assert.Empty(config.Points);
        Assert.True(entry.Satisfied);
        Assert.True(entry.IsValid);
        Assert.Null(entry.InvalidReason);

        Task SetRequiredAsync(Guid? layout, Guid[] points) => db.Database.ExecuteSqlAsync($"""
            UPDATE statistics.statistics_item_config
            SET required_course_layout_id = {layout}, required_course_point_ids = {points}
            WHERE id = {configId}
            """);

        async Task<(Guid? Layout, Guid[] Points)> ConfigAsync()
        {
            await using var raw = new NpgsqlConnection(connection);
            await raw.OpenAsync();
            await using var command = new NpgsqlCommand("""
                SELECT required_course_layout_id, required_course_point_ids FROM statistics.statistics_item_config WHERE id = @id
                """, raw);
            command.Parameters.AddWithValue("id", configId);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return (reader.IsDBNull(0) ? null : reader.GetGuid(0), reader.GetFieldValue<Guid[]>(1));
        }

        async Task<(bool Satisfied, bool IsValid, int? InvalidReason, DateTime TimeStart, DateTime TimeEnd)> EntryAsync()
        {
            await using var raw = new NpgsqlConnection(connection);
            await raw.OpenAsync();
            await using var command = new NpgsqlCommand("""
                SELECT required_course_points_satisfied, is_valid, invalid_reason, time_start, time_end
                FROM statistics.statistics_entry WHERE id = @id
                """, raw);
            command.Parameters.AddWithValue("id", entryId);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return (reader.GetBoolean(0), reader.GetBoolean(1), reader.IsDBNull(2) ? null : reader.GetInt32(2),
                reader.GetDateTime(3), reader.GetDateTime(4));
        }
    }
}

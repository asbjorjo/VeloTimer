using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Storage;
using VeloTime.TestSupport;

namespace VeloTime.Workers.Test;

/// <summary>Device recordings move from a row per second (<c>device_sample</c>) to a row per recording without losing a value.</summary>
public sealed class DeviceRecordingDataPostgreSqlTests : IAsyncLifetime
{
    private const string Before = "20261222180054_AddRiderTotalMass";
    private static readonly DateTime Start = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);
    private readonly string databaseName = $"statistics_device_data_{Guid.NewGuid():N}";
    private string connectionString = "";
    private string adminConnectionString = "";

    public async Task InitializeAsync()
    {
        adminConnectionString = IntegrationEnvironment.Get("VELOTIME_TEST_STATISTICS_POSTGRES") ?? "";
        if (string.IsNullOrWhiteSpace(adminConnectionString)) return;
        await ExecuteAsync(adminConnectionString, $"CREATE DATABASE \"{databaseName}\"");
        connectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = databaseName }.ConnectionString;
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
            await ExecuteAsync(adminConnectionString, $"DROP DATABASE \"{databaseName}\" WITH (FORCE)");
    }

    [PostgreSqlStatisticsFact]
    public async Task The_migration_copies_every_recording_as_the_code_would_store_it()
    {
        // A ride with gaps in time and values and a distance that starts again, and one with heart rate only.
        var ride = Enumerable.Range(0, 3000).Where(i => i % 400 != 7).Select(i => new DeviceRecord(Start.AddSeconds(i < 2000 ? i : i + 3600),
            i % 97 == 0 ? null : (float)((i < 1500 ? 28591.81 : 0.07) + i * 12.43), i % 89 == 0 ? null : (float)(12.43 + i % 13 * 0.217),
            i < 5 ? null : 120 + i % 60, i % 71 == 0 ? null : i % 7 * 150, i % 71 == 0 ? null : 95 + i % 5)).ToList();
        var pulse = Enumerable.Range(0, 60).Select(i => new DeviceRecord(Start.AddDays(1).AddSeconds(i), null, null, 140 + i % 3, null, null)).ToList();
        var (rideId, pulseId, lateId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var storage = CreateStorage();
        var migrator = storage.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);
        await InsertSamplesAsync(rideId, ride);
        await InsertSamplesAsync(pulseId, pulse);

        await migrator.MigrateAsync();

        foreach (var (id, records) in new[] { (rideId, ride), (pulseId, pulse) })
        {
            var copied = await storage.Set<DeviceRecordingData>().AsNoTracking().SingleAsync(d => d.RecordingId == id);
            var expected = DeviceRecordingData.From(id, records);
            Assert.Equal(expected.Records(), copied.Records());
            Assert.Equal(expected.TimeStart, copied.TimeStart);
            Assert.Equal(expected.TimeDeltas, copied.TimeDeltas);
            Assert.Equal(expected.DistanceDeltas, copied.DistanceDeltas);
            Assert.Equal(expected.Speed, copied.Speed);
            Assert.Equal(expected.HeartRate, copied.HeartRate);
            Assert.Equal(expected.Power, copied.Power);
            Assert.Equal(expected.Cadence, copied.Cadence);
            Assert.All(copied.Records().Zip(records), pair => Assert.Equal(pair.Second.DistanceMetres ?? -1, pair.First.DistanceMetres ?? -1, 0.0051));
        }

        // During the rollout old pods store a new file and add records to a copied recording, and a new pod adds to another.
        // Copying again takes along what the old pods stored and leaves the new pod's alone.
        await InsertSamplesAsync(lateId, pulse);
        var changed = await storage.Set<DeviceRecordingData>().SingleAsync(d => d.RecordingId == rideId);
        List<DeviceRecord> longer = [.. ride, ride[^1] with { Time = ride[^1].Time.AddSeconds(1) }];
        changed.Set(longer);
        await storage.SaveChangesAsync();
        List<DeviceRecord> added = [.. pulse, new(pulse[^1].Time.AddMinutes(20), null, null, 99, null, null)];
        await InsertSamplesAsync(pulseId, added[^1..], recording: false);
        await storage.Database.ExecuteSqlRawAsync(CopySql());
        Assert.Equal(pulse, (await storage.Set<DeviceRecordingData>().AsNoTracking().SingleAsync(d => d.RecordingId == lateId)).Records());
        var widened = await storage.Set<DeviceRecordingData>().AsNoTracking().SingleAsync(d => d.RecordingId == pulseId);
        Assert.Equal(added, widened.Records());
        Assert.Equal(2, widened.Revision);
        Assert.Equal(DeviceRecordingData.From(rideId, longer).Records(),
            (await storage.Set<DeviceRecordingData>().AsNoTracking().SingleAsync(d => d.RecordingId == rideId)).Records());
    }

    [PostgreSqlStatisticsFact]
    public async Task A_save_over_a_newer_revision_fails_and_a_recording_takes_its_data_with_it()
    {
        await using var storage = CreateStorage();
        await storage.Database.MigrateAsync();
        var id = Guid.NewGuid();
        DeviceRecord At(int second, int watts) => new(Start.AddSeconds(second), null, null, null, watts, null);
        storage.Add(new DeviceRecording
        {
            Id = id, UserId = Guid.NewGuid(), TimeStart = Start, TimeEnd = Start.AddSeconds(1), UploadedAt = Start, ContentHash = "a",
            Data = DeviceRecordingData.From(id, [At(0, 200), At(1, 210)])
        });
        await storage.SaveChangesAsync();
        await using (var other = CreateStorage())
        {
            (await other.Set<DeviceRecordingData>().SingleAsync()).Set([At(0, 200), At(1, 210), At(2, 220)]);
            await other.SaveChangesAsync();
        }

        (await storage.Set<DeviceRecordingData>().SingleAsync()).Set([At(0, 200), At(1, 210), At(3, 230)]);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => storage.SaveChangesAsync());

        storage.ChangeTracker.Clear();
        Assert.Equal(Start.AddSeconds(2), (await storage.Set<DeviceRecordingData>().AsNoTracking().SingleAsync()).Times()[^1]);
        await storage.Set<DeviceRecording>().ExecuteDeleteAsync();
        Assert.False(await storage.Set<DeviceRecordingData>().AnyAsync());
    }

    /// <summary>The copy as the migration runs it.</summary>
    private static string CopySql() => (string)typeof(StatisticsDbContext).Assembly
        .GetType("VeloTime.Module.Statistics.Migrations.DeviceRecordingDataCopyV1", throwOnError: true)!
        .GetField("Sql", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetRawConstantValue()!;

    /// <summary>A recording as the release before stored it.</summary>
    private async Task InsertSamplesAsync(Guid id, List<DeviceRecord> records, bool recording = true)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO statistics.device_recording (id, user_id, source, time_start, time_end, uploaded_at, content_hash)
            VALUES ($1, $1, 'upload', $2, $3, $3, 'a')
            """, connection) { Parameters = { new() { Value = id }, new() { Value = records[0].Time }, new() { Value = records[^1].Time } } })
            if (recording) await insert.ExecuteNonQueryAsync();
        await using var samples = new NpgsqlCommand("""
            INSERT INTO statistics.device_sample (recording_id, time, distance_metres, speed, heart_rate, power, cadence)
            SELECT $1, * FROM unnest($2, $3, $4, $5, $6, $7)
            """, connection)
        {
            Parameters =
            {
                new() { Value = id }, new() { Value = records.Select(r => r.Time).ToArray() },
                new() { Value = records.Select(r => r.DistanceMetres).ToArray() }, new() { Value = records.Select(r => r.Speed).ToArray() },
                new() { Value = records.Select(r => (short?)r.HeartRate).ToArray() }, new() { Value = records.Select(r => r.Power).ToArray() },
                new() { Value = records.Select(r => (short?)r.Cadence).ToArray() }
            }
        };
        await samples.ExecuteNonQueryAsync();
    }

    private StatisticsDbContext CreateStorage() =>
        new(new DbContextOptionsBuilder<StatisticsDbContext>().UseNpgsql(connectionString,
                postgres => postgres.MigrationsHistoryTable("__ef_migrations_history", "ef"))
            .UseSnakeCaseNamingConvention().Options);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

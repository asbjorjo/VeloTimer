using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Timing.Storage;
using Assert = Xunit.Assert;
using VeloTime.TestSupport;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>
/// Real PostgreSQL checks for loop status storage: the migrated schema, the least/greatest rollup upsert, and that
/// concurrent, shuffled and replayed deliveries give one raw row per sample and the same rollup.
/// </summary>
public sealed class LoopStatusPostgreSqlTests : IAsyncLifetime
{
    private readonly string databaseName = $"loop_status_{Guid.NewGuid():N}";
    private string connectionString = "";
    private string adminConnectionString = "";
    private ServiceProvider? services;

    public async Task InitializeAsync()
    {
        adminConnectionString = IntegrationEnvironment.Get("VELOTIME_TEST_OUTBOX_POSTGRES") ?? "";
        if (string.IsNullOrWhiteSpace(adminConnectionString)) return;
        await ExecuteSql(adminConnectionString, $"CREATE DATABASE \"{databaseName}\"");
        connectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = databaseName }.ConnectionString;
        services = new ServiceCollection()
            .AddDbContext<TimingDbContext>(options => options.UseNpgsql(connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "ef")).UseSnakeCaseNamingConvention())
            .AddHybridCache().Services
            .AddScoped<InstallationService>()
            .AddScoped<LoopStatusService>()
            .AddScoped<LoopHealthQuery>()
            .AddScoped<LoopHealthService>()
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TimingDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (services is not null) await services.DisposeAsync();
        if (!string.IsNullOrWhiteSpace(connectionString))
            await ExecuteSql(adminConnectionString, $"DROP DATABASE \"{databaseName}\" WITH (FORCE)");
    }

    [PostgreSqlOutboxFact]
    public async Task ConcurrentShuffledAndReplayedSamplesGiveOneRowEachAndTheExpectedRollup()
    {
        var start = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);
        var samples = Enumerable.Range(0, 120).Select(i => new LoopStatusObservation("pg-agent", "finish", start.AddSeconds(5 * i),
            Noise: 10 + i % 7, DecoderTemperature: i % 3 == 0 ? null : 300 + i % 5, InputVoltage: 12,
            LoopTriggers: i % 2, TimeSynchronised: i % 10 != 0, NoiseSharesStrengthScale: i % 2 == 0)).ToArray();
        // Resolve installation and timing point once so concurrent deliveries race only on the samples.
        await Record(samples[0]);

        var deliveries = samples.Concat(samples.Reverse()).OrderBy(s => s.Time.Ticks * 7919 % 1009).ToArray();
        await Parallel.ForEachAsync(deliveries, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (sample, _) => await Record(sample));

        Assert.Equal(120, await Scalar("SELECT count(*)::int FROM timing.loop_status"));
        Assert.Equal(2, await Scalar("SELECT count(*)::int FROM timing.loop_status_rollup"));
        foreach (var bucket in samples.GroupBy(s => LoopStatusRollup.BucketOf(s.Time)))
        {
            var temperatures = bucket.Where(s => s.DecoderTemperature is not null).Select(s => s.DecoderTemperature!.Value).ToArray();
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT samples, noise_sum, noise_min, noise_max, temperature_samples, temperature_sum, temperature_min, temperature_max, " +
                "triggers_sum, sync_samples, unsynchronised_samples, shared_scale_samples FROM timing.loop_status_rollup WHERE bucket_start = @b", connection);
            command.Parameters.AddWithValue("b", bucket.Key);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(bucket.Count(), reader.GetInt32(0));
            Assert.Equal(bucket.Sum(s => s.Noise), reader.GetDouble(1), 6);
            Assert.Equal(bucket.Min(s => s.Noise), reader.GetDouble(2));
            Assert.Equal(bucket.Max(s => s.Noise), reader.GetDouble(3));
            Assert.Equal(temperatures.Length, reader.GetInt32(4));
            Assert.Equal(temperatures.Sum(), reader.GetDouble(5), 6);
            Assert.Equal(temperatures.Min(), reader.GetDouble(6));
            Assert.Equal(temperatures.Max(), reader.GetDouble(7));
            Assert.Equal(bucket.Sum(s => s.LoopTriggers ?? 0), reader.GetInt64(8));
            Assert.Equal(bucket.Count(), reader.GetInt32(9));
            Assert.Equal(bucket.Count(s => s.TimeSynchronised == false), reader.GetInt32(10));
            Assert.Equal(bucket.Count(s => s.NoiseSharesStrengthScale == true), reader.GetInt32(11));
        }
    }

    [PostgreSqlOutboxFact]
    public async Task RollupKeepsMinAndMaxWhenLaterSamplesOmitAValue()
    {
        var time = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);
        await Record(new LoopStatusObservation("pg-agent", "finish", time, 5, InputVoltage: 12.5));
        await Record(new LoopStatusObservation("pg-agent", "finish", time.AddSeconds(5), 7));
        await Record(new LoopStatusObservation("pg-agent", "finish", time.AddSeconds(10), 3, InputVoltage: 11.5));

        Assert.Equal(1, await Scalar(
            "SELECT count(*)::int FROM timing.loop_status_rollup WHERE samples = 3 AND noise_min = 3 AND noise_max = 7 " +
            "AND voltage_samples = 2 AND voltage_min = 11.5 AND voltage_max = 12.5 AND temperature_min IS NULL AND sync_samples = 0"));
    }

    [PostgreSqlOutboxFact]
    public async Task LoopHealthQueryReadsLatestStatusRecentNoiseAndFlaggedPassings()
    {
        var now = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
        await Record(new LoopStatusObservation("pg-agent", "finish", now.AddMinutes(-10), 40));
        await Record(new LoopStatusObservation("pg-agent", "finish", now.AddMinutes(-1), 10, TimeSynchronised: false));
        await Record(new LoopStatusObservation("pg-agent", "finish", now.AddSeconds(-20), 20, TimeSynchronised: true));
        await using (var scope = services!.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
            var point = await storage.Set<TimingPoint>().SingleAsync();
            var transponder = new MylapsProChipTransponder { SystemId = "106187718" };
            storage.Add(transponder);
            await storage.SaveChangesAsync();
            storage.AddRange(
                new Passing { SourcePassingId = Guid.NewGuid(), InstallationId = point.InstallationId, TimingPointId = point.Id, TransponderId = transponder.Id, Time = now.AddMinutes(-2), LowHits = true },
                new Passing { SourcePassingId = Guid.NewGuid(), InstallationId = point.InstallationId, TimingPointId = point.Id, TransponderId = transponder.Id, Time = now.AddMinutes(-3), LowStrength = true, LowBattery = true });
            await storage.SaveChangesAsync();
        }

        await using var read = services!.CreateAsyncScope();
        var loop = Assert.Single(await read.ServiceProvider.GetRequiredService<LoopHealthQuery>().ReadAsync(now));
        Assert.Equal(("pg-agent", "finish"), (loop.AgentId, loop.LoopId));
        Assert.Equal(now.AddSeconds(-20), loop.LastStatusAt);
        Assert.True(loop.TimeSynchronised);
        Assert.Equal(15, loop.RecentNoise);
        Assert.Equal((2, 1, 1, 1), (loop.RecentPassings, loop.RecentLowStrength, loop.RecentLowHits, loop.RecentLowBattery));
    }

    [PostgreSqlOutboxFact]
    public async Task SeriesMergesRollupsAndBinsPassingsPerBucket()
    {
        var start = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);
        // Two hours of status every minute; noise rises by one each minute. Every sample declares a shared scale.
        for (var i = 0; i < 120; i++)
            await Record(new LoopStatusObservation("pg-agent", "finish", start.AddMinutes(i), Noise: i, DecoderTemperature: 300,
                TimeSynchronised: i != 30, NoiseSharesStrengthScale: true));
        Guid installationId, pointId, weakId, strongId;
        await using (var scope = services!.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
            var point = await storage.Set<TimingPoint>().SingleAsync();
            (installationId, pointId) = (point.InstallationId, point.Id);
            var other = new TimingPoint { SystemId = "start", Description = "", InstallationId = installationId };
            var weak = new MylapsProChipTransponder { SystemId = "106187718" };
            var strong = new MylapsProChipTransponder { SystemId = "106187719" };
            storage.AddRange(other, weak, strong);
            await storage.SaveChangesAsync();
            (weakId, strongId) = (weak.Id, strong.Id);
            Passing At(Guid tp, Guid transponder, int minute, double? strength, int? hits, bool lowStrength = false, bool lowHits = false) => new()
            {
                SourcePassingId = Guid.NewGuid(), InstallationId = installationId, TimingPointId = tp, TransponderId = transponder,
                Time = start.AddMinutes(minute), Strength = strength, Hits = hits, LowStrength = lowStrength, LowHits = lowHits
            };
            storage.AddRange(
                // First hour at finish: strengths 10..100 (10 passings) from the strong chip, plus a weak read.
                Enumerable.Range(1, 10).Select(i => At(pointId, strongId, i * 5, i * 10, 40))
                    .Append(At(pointId, weakId, 3, 5, 4, lowStrength: true, lowHits: true))
                    // Second hour at finish: one passing without signal values.
                    .Append(At(pointId, strongId, 70, null, null))
                    // The weak chip is weak at the other loop too.
                    .Append(At(other.Id, weakId, 4, 6, 3, lowStrength: true))
                    .Append(At(other.Id, weakId, 64, 50, 30)));
            await storage.SaveChangesAsync();
        }

        await using var read = services!.CreateAsyncScope();
        var service = read.ServiceProvider.GetRequiredService<LoopHealthService>();
        var series = (await service.GetSeriesAsync(installationId, start, start.AddHours(2), "1h", [pointId]))!;

        Assert.Equal(3600, series.BucketSeconds);
        var loop = Assert.Single(series.Loops);
        Assert.Equal("finish", loop.LoopId);
        Assert.Equal(2, loop.Buckets.Count);
        var first = loop.Buckets[0];
        Assert.Equal(new DateTimeOffset(start), first.Start);
        Assert.Equal((60, 0d, 29.5, 59d), (first.StatusSamples, first.NoiseMin!.Value, first.NoiseMean!.Value, first.NoiseMax!.Value));
        Assert.Equal((300d, 300d, 300d), (first.TemperatureMin!.Value, first.TemperatureMean!.Value, first.TemperatureMax!.Value));
        Assert.Null(first.VoltageMean);
        Assert.Equal((60, 1), (first.SyncSamples, first.UnsynchronisedSamples));
        Assert.Equal((11, 1, 1, 0), (first.Passings, first.LowStrengthPassings, first.LowHitsPassings, first.LowBatteryPassings));
        Assert.Equal((2, 1, 1), (first.Transponders, first.LowStrengthTransponders, first.LowHitsTransponders));
        Assert.Equal(555d / 11, first.MeanStrength!.Value, 6);
        Assert.Equal(10, first.P10Strength!.Value, 6);
        Assert.Equal(404d / 11, first.MeanHits!.Value, 6);
        Assert.Equal(555d / 11 / 29.5, first.SignalToNoise!.Value, 6);
        var second = loop.Buckets[1];
        Assert.Equal((60, 1), (second.StatusSamples, second.Passings));
        Assert.Null(second.MeanStrength);
        Assert.Null(second.P10Strength);
        Assert.Null(second.SignalToNoise);

        var all = (await service.GetSeriesAsync(installationId, start, start.AddHours(2), "auto", null))!;
        Assert.Equal(300, all.BucketSeconds);
        Assert.Equal(["finish", "start"], all.Loops.Select(l => l.LoopId));
        Assert.Equal(24, all.Loops[0].Buckets.Count); // Every passing falls in one of the 24 status buckets.
        Assert.Equal(2, all.Loops[1].Buckets.Count);

        var transponders = (await service.GetWeakTranspondersAsync(installationId, start, start.AddHours(2)))!;
        var weakest = Assert.Single(transponders);
        Assert.Equal(weakId, weakest.TransponderId);
        Assert.Equal((3, 2, 1, 2d / 3, 2, 2), (weakest.Passings, weakest.LowStrengthPassings, weakest.LowHitsPassings, weakest.LowRatio,
            weakest.Loops, weakest.WeakLoops));
        Assert.Equal("HT-24422", weakest.DisplayCode);
        Assert.Null(await service.GetSeriesAsync(Guid.NewGuid(), start, start.AddHours(1), "auto", null));
    }

    private async Task Record(LoopStatusObservation observation)
    {
        await using var scope = services!.CreateAsyncScope();
        await TimingTestAgents.RegisterAsync(scope.ServiceProvider.GetRequiredService<TimingDbContext>(), observation.AgentId);
        await scope.ServiceProvider.GetRequiredService<LoopStatusService>().RecordAsync(observation);
    }

    private async Task<int> Scalar(string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task ExecuteSql(string connection, string sql)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand(sql, db);
        await command.ExecuteNonQueryAsync();
    }
}

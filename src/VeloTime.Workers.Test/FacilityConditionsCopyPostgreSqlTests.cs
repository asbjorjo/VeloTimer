using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using VeloTime.Module.Conditions.Client;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;
using VeloTime.TestSupport;

namespace VeloTime.Workers.Test;

/// <summary>Statistics' hourly conditions copy replaces a range with what Conditions reports, and is idempotent.</summary>
public sealed class FacilityConditionsCopyPostgreSqlTests : IAsyncLifetime
{
    private static readonly DateTime From = new(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Hall = Guid.Parse("c0de0000-0000-4000-8000-0000000000b1");
    private static readonly Guid Track = Guid.Parse("c0de0000-0000-4000-8000-0000000000b2");
    private readonly string databaseName = $"statistics_conditions_{Guid.NewGuid():N}";
    private string connectionString = "";
    private string adminConnectionString = "";

    public async Task InitializeAsync()
    {
        adminConnectionString = IntegrationEnvironment.Get("VELOTIME_TEST_STATISTICS_POSTGRES") ?? "";
        if (string.IsNullOrWhiteSpace(adminConnectionString)) return;
        await ExecuteAsync(adminConnectionString, $"CREATE DATABASE \"{databaseName}\"");
        connectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = databaseName }.ConnectionString;
        await using var storage = CreateStorage();
        await storage.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
            await ExecuteAsync(adminConnectionString, $"DROP DATABASE \"{databaseName}\" WITH (FORCE)");
    }

    [PostgreSqlStatisticsFact]
    public async Task Replace_inserts_updates_only_changes_and_deletes_hours_no_longer_listed()
    {
        var to = From.AddHours(3);
        List<FacilityConditionsHourRow> first =
        [
            Row(Hall, From, 1.20, estimated: true),
            Row(Hall, From.AddHours(1), 1.21, estimated: true),
            Row(Track, From, 1.25),
            // Outside the range: ignored.
            Row(Track, to, 1.30),
        ];
        await using (var storage = CreateStorage())
            Assert.Equal(3, await Copy(storage).ReplaceAsync(From, to, first, default));

        await using (var storage = CreateStorage())
        {
            // The same hours again change nothing.
            Assert.Equal(0, await Copy(storage).ReplaceAsync(From, to, first, default));
            // One hour restated, one gone (Track switched conditions off), one new.
            List<FacilityConditionsHourRow> second =
            [
                Row(Hall, From, 1.20, estimated: true),
                Row(Hall, From.AddHours(1), 1.22, estimated: true),
                Row(Hall, From.AddHours(2), 1.23, estimated: true),
            ];
            Assert.Equal(3, await Copy(storage).ReplaceAsync(From, to, second, default));
        }

        await using (var storage = CreateStorage())
        {
            var hours = await storage.Set<FacilityConditionsHour>().AsNoTracking()
                .OrderBy(hour => hour.FacilityId).ThenBy(hour => hour.HourStart).ToListAsync();
            Assert.All(hours, hour => Assert.Equal(Hall, hour.FacilityId));
            Assert.Equal([1.20, 1.22, 1.23], hours.Select(hour => hour.AirDensity!.Value).ToArray());
            Assert.All(hours, hour => Assert.True(hour.AirDensityEstimated));
            Assert.Equal("Typical", hours[0].TemperatureSource);
            Assert.Equal(DateTimeKind.Utc, hours[0].HourStart.Kind);

            // An empty answer clears the range, and only the range.
            Assert.Equal(1, await Copy(storage).ReplaceAsync(From.AddHours(2), to, [], default));
            Assert.Equal(2, await storage.Set<FacilityConditionsHour>().CountAsync());
        }
    }

    [PostgreSqlStatisticsFact]
    public async Task Worker_copies_a_long_range_in_ranges_the_conditions_api_accepts()
    {
        var calls = new List<(DateTimeOffset From, DateTimeOffset To)>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped(_ => CreateStorage());
        services.AddScoped<FacilityConditionsCopy>();
        services.AddSingleton(ConditionsStub.Create((from, to) =>
        {
            calls.Add((from, to));
            return [new FacilityConditionsHourDTO
            {
                FacilityId = Hall, Time = from, Environment = ConditionsEnvironment.Indoor, Pressure = 100_000,
                Temperature = 291.15, RelativeHumidity = 0.5, TemperatureSource = ConditionsSourceKind.Typical,
                OutsideTemperature = 275.15, OutsideRelativeHumidity = 0.8, AirDensity = 1.19, AirDensityEstimated = true,
            }];
        }));
        await using var provider = services.BuildServiceProvider();
        var worker = new ConditionsSyncWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ConditionsSyncOptions()), TimeProvider.System, NullLogger<ConditionsSyncWorker>.Instance);

        var from = new DateTimeOffset(From);
        Assert.Equal(2, await worker.CopyAsync(from, from.AddDays(40), default));
        Assert.Equal([(from, from.AddDays(31)), (from.AddDays(31), from.AddDays(40))], calls);
        await using var storage = CreateStorage();
        var hours = await storage.Set<FacilityConditionsHour>().AsNoTracking().OrderBy(hour => hour.HourStart).ToListAsync();
        Assert.Equal([From, From.AddDays(31)], hours.Select(hour => hour.HourStart).ToArray());
        Assert.Equal("Indoor", hours[0].Environment);
        Assert.Equal("Typical", hours[0].TemperatureSource);
    }

    [PostgreSqlStatisticsFact]
    public async Task Worker_reads_the_whole_history_at_start_and_every_full_interval_and_the_recent_hours_between()
    {
        var calls = new List<DateTimeOffset>();
        var clock = new SteppedClock(new DateTimeOffset(2026, 12, 20, 21, 50, 0, TimeSpan.Zero));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped(_ => CreateStorage());
        services.AddScoped<FacilityConditionsCopy>();
        services.AddSingleton(ConditionsStub.Create((from, _) =>
        {
            lock (calls) calls.Add(from);
            return [];
        }));
        await using var provider = services.BuildServiceProvider();
        var options = new ConditionsSyncOptions { FullDays = 62 };
        var worker = new ConditionsSyncWorker(provider.GetRequiredService<IServiceScopeFactory>(), Options.Create(options), clock,
            NullLogger<ConditionsSyncWorker>.Instance);

        async Task<int> Round()
        {
            calls.Clear();
            await worker.RunAsync(default);
            return calls.Count;
        }
        Assert.Equal(3, await Round()); // start: 62 days in 31-day ranges, plus the current hour
        clock.Now = clock.Now.AddMinutes(15);
        Assert.Equal(1, await Round()); // the recent 48 hours
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 22, 0, 0, TimeSpan.Zero), calls[0]);
        clock.Now = clock.Now.AddMinutes(45);
        Assert.Equal(3, await Round()); // an hour after the last full round: the whole history again
    }

    private sealed class SteppedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Answers <see cref="IConditionsClient.ListConditionsHoursAsync(DateTimeOffset, DateTimeOffset, CancellationToken)"/> only.</summary>
    public class ConditionsStub : DispatchProxy
    {
        private Func<DateTimeOffset, DateTimeOffset, ICollection<FacilityConditionsHourDTO>> answer = (_, _) => [];

        public static IConditionsClient Create(Func<DateTimeOffset, DateTimeOffset, ICollection<FacilityConditionsHourDTO>> answer)
        {
            var client = DispatchProxy.Create<IConditionsClient, ConditionsStub>();
            ((ConditionsStub)(object)client).answer = answer;
            return client;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IConditionsClient.ListConditionsHoursAsync)
                ? Task.FromResult(answer((DateTimeOffset)args![0]!, (DateTimeOffset)args[1]!))
                : throw new NotSupportedException(targetMethod?.Name);
    }

    private static FacilityConditionsHourRow Row(Guid facility, DateTime hour, double density, bool estimated = false) =>
        new(facility, hour, estimated ? "Indoor" : "Outdoor", 100_000, estimated ? 291.15 : 275.15, estimated ? 0.5 : 0.8,
            estimated ? "Typical" : "MetForecast", 275.15, 0.8, density, estimated);

    private static FacilityConditionsCopy Copy(StatisticsDbContext storage) => new(storage, TimeProvider.System);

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

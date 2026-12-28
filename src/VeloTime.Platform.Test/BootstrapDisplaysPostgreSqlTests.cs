using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Mapping;
using VeloTime.Module.Displays.Storage;
using VeloTime.Module.Facilities.Model;
using VeloTime.Module.Facilities.Storage;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Timing.Storage;
using VeloTime.TestSupport;

namespace VeloTime.Platform.Test;

public sealed class BootstrapPostgresFactAttribute : FactAttribute
{
    public const string ConfigurationKey = "DISPLAYS_API_TEST_ADMIN_CONNECTION";

    public BootstrapPostgresFactAttribute()
    {
        if (IntegrationEnvironment.IsMissing(ConfigurationKey))
            Skip = $"Set {ConfigurationKey} to a disposable PostgreSQL server to seed the Bootstrap displays.";
    }
}

/// <summary>
/// Runs the Bootstrap worker with its production storage registration against migrated PostgreSQL schemas, twice,
/// and checks the seeded info screens (docs/info-screens-plan.md, phase 5).
/// </summary>
public sealed class BootstrapDisplaysPostgreSqlTests
{
    [BootstrapPostgresFact]
    public async Task BootstrapWorker_SeedsTheThreeSolaDisplaysOnceAndValid()
    {
        var admin = new NpgsqlConnectionStringBuilder(IntegrationEnvironment.Get(BootstrapPostgresFactAttribute.ConfigurationKey))
        {
            Pooling = false
        };
        Assert.Equal("postgres", admin.Database);
        var databaseName = "bootstrap_displays_test_" + Guid.NewGuid().ToString("N");
        await ExecuteAsync(admin.ConnectionString, $"CREATE DATABASE \"{databaseName}\" TEMPLATE template0");
        try
        {
            var connectionString = new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = databaseName }.ConnectionString;
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:velotimedb"] = connectionString });
            builder.AddModuleStorage<FacilityDbContext>(connectionName: "velotimedb");
            builder.AddModuleStorage<StatisticsDbContext>(connectionName: "velotimedb");
            builder.AddModuleStorage<TimingDbContext>(connectionName: "velotimedb");
            builder.AddModuleStorage<DisplaysDbContext>(connectionName: "velotimedb");
            builder.AddModuleStorage<ChallengesDbContext>(connectionName: "velotimedb");
            using var host = builder.Build();

            await using (var scope = host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<FacilityDbContext>().Database.MigrateAsync();
                await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>().Database.MigrateAsync();
                await scope.ServiceProvider.GetRequiredService<TimingDbContext>().Database.MigrateAsync();
                await scope.ServiceProvider.GetRequiredService<DisplaysDbContext>().Database.MigrateAsync();
                await scope.ServiceProvider.GetRequiredService<ChallengesDbContext>().Database.MigrateAsync();
            }

            await RunWorkerAsync(host.Services);
            await RunWorkerAsync(host.Services);

            await using var check = host.Services.CreateAsyncScope();
            var displays = await check.ServiceProvider.GetRequiredService<DisplaysDbContext>().Displays.AsNoTracking()
                .Include(d => d.Pages).ThenInclude(p => p.Panels).AsSplitQuery().OrderBy(d => d.Slug).ToListAsync();
            var facility = await check.ServiceProvider.GetRequiredService<FacilityDbContext>().Set<Facility>()
                .SingleAsync(f => f.Name == "Sola Arena");
            var items = await check.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<StatisticsItem>()
                .ToDictionaryAsync(i => i.Id, i => i.Name);

            Assert.Equal(["sola-lap-challenge", "sola-laps", "sola-records"], displays.Select(d => d.Slug));
            foreach (var display in displays)
            {
                Assert.True(display.IsEnabled);
                Assert.Equal(facility.Id, display.FacilityId);
                Assert.Equal(DisplayLanguage.NorwegianBokmal, display.Language);
                Assert.Equal("Europe/Oslo", display.TimeZone);
                Assert.Equal("Sola Arena", display.Header.Title);
                Assert.Equal(1, display.Version);
                Assert.Equal(Enumerable.Range(0, display.Pages.Count), display.Pages.OrderBy(p => p.Order).Select(p => p.Order));

                // What the admin API would accept unchanged: the stored draft is valid and already normalised.
                var draft = display.ToDraft();
                var normalised = DisplayRules.Normalize(draft, out var errors);
                Assert.Empty(errors);
                Assert.NotNull(normalised);
                Assert.Equal(JsonSerializer.Serialize(draft), JsonSerializer.Serialize(normalised));
                foreach (var panel in draft.Pages.SelectMany(p => p.Panels))
                    if (panel.Settings.ItemId is { } item) Assert.True(items.ContainsKey(item), $"{display.Slug}: unknown item {item}");
            }

            var laps = displays.Single(d => d.Slug == "sola-laps").ToDraft();
            var latest = Assert.Single(Assert.Single(laps.Pages).Panels);
            Assert.Equal(DisplayPanelKind.LatestResults, latest.Kind);
            Assert.Equal("Lap", items[latest.Settings.ItemId!.Value]);

            var records = displays.Single(d => d.Slug == "sola-records").ToDraft();
            Assert.Equal(
                [DisplayPeriodKind.AllTime, DisplayPeriodKind.Today, DisplayPeriodKind.ThisMonth, DisplayPeriodKind.Season, DisplayPeriodKind.PreviousSeason],
                records.Pages.Select(p => p.Panels[0].Settings.Period!.Kind));
            foreach (var page in records.Pages)
            {
                Assert.Equal(["Lap", "200m", "4000m"],
                    page.Panels.Where(p => p.Kind == DisplayPanelKind.Leaderboard).Select(p => items[p.Settings.ItemId!.Value]));
                Assert.Single(page.Panels, p => p.Kind == DisplayPanelKind.LapTotals);
                Assert.All(page.Panels, p => Assert.Equal(page.Panels[0].Settings.Period, p.Settings.Period));
            }

            var screen = displays.Single(d => d.Slug == "sola-lap-challenge").ToDraft();
            var ranking = Assert.Single(Assert.Single(screen.Pages).Panels);
            Assert.Equal(DisplayPanelKind.Challenge, ranking.Kind);
            Assert.Equal((24, 2), (ranking.Settings.Rows, ranking.Settings.ColumnCount));
            var challenge = await check.ServiceProvider.GetRequiredService<ChallengesDbContext>().Challenges.AsNoTracking()
                .Include(c => c.Facilities).Include(c => c.Goals).AsSplitQuery().SingleAsync();
            Assert.Equal((ranking.Settings.ChallengeId, ChallengeStatus.Published), (challenge.Id, challenge.Status));
            Assert.Equal(facility.Id, Assert.Single(challenge.Facilities).FacilityId);
            Assert.Equal(300, Assert.Single(challenge.Goals).Target);
            // v1's Sola 300 window: 24 December 00:00 to 1 January 00:00 in Oslo.
            var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
            Assert.Equal((12, 24, TimeSpan.Zero), Wall(challenge.FromUtc));
            Assert.Equal((1, 1, TimeSpan.Zero), Wall(challenge.ToUtc));
            Assert.Equal(TimeSpan.FromDays(8), challenge.ToUtc - challenge.FromUtc);
            (int, int, TimeSpan) Wall(DateTime instant)
            {
                var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(instant, DateTimeKind.Utc), oslo);
                return (local.Month, local.Day, local.TimeOfDay);
            }
        }
        finally
        {
            await ExecuteAsync(admin.ConnectionString, $"DROP DATABASE \"{databaseName}\" WITH (FORCE)");
        }
    }

    private static async Task RunWorkerAsync(IServiceProvider services)
    {
        var lifetime = new StopRecorder();
        var worker = new global::Worker(services, lifetime);
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!;
        Assert.True(lifetime.StopRequested);
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class StopRecorder : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public bool StopRequested { get; private set; }
        public void StopApplication() => StopRequested = true;
    }
}

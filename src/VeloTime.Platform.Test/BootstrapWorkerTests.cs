using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VeloTime.Module.Displays.Model;
using VeloTime.Module.Challenges.Storage;
using VeloTime.Module.Displays.Storage;
using VeloTime.Module.Facilities.Model;
using VeloTime.Module.Facilities.Storage;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Platform.Test;

public sealed class BootstrapWorkerTests
{
    [Fact]
    public async Task BootstrapWorker_SeedsModuleDataAndIsIdempotent()
    {
        await using var database = await BootstrapDatabase.CreateAsync();

        await RunWorkerAsync(database.Services);
        var firstCounts = await database.ReadCountsAsync();

        // x2-sola-dev and the p3-oval-dev skating oval: Timing refuses agents nobody registered.
        Assert.Equal(2, firstCounts.Installations);
        Assert.Equal(9, firstCounts.TimingPoints);
        Assert.Equal(2, firstCounts.Facilities);
        Assert.Equal(9, firstCounts.CourseSegments);
        // Seven cycling items (the lap shared) and five skating distances.
        Assert.Equal(12, firstCounts.StatisticsItems);
        Assert.Equal(18, firstCounts.StatisticsConfigs);
        Assert.Equal(3, firstCounts.Displays);
        Assert.Equal(1, firstCounts.Challenges);

        await RunWorkerAsync(database.Services);
        var secondCounts = await database.ReadCountsAsync();

        Assert.Equal(firstCounts, secondCounts);
    }

    [Fact]
    public async Task BootstrapWorker_SeedsTheSkatingOvalWithItsLoopsLayoutSportAndLap()
    {
        await using var database = await BootstrapDatabase.CreateAsync();
        await RunWorkerAsync(database.Services);

        await using var scope = database.Services.CreateAsyncScope();
        var timing = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
        var facilities = scope.ServiceProvider.GetRequiredService<FacilityDbContext>();
        var statistics = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        var oval = await timing.Set<Installation>().Include(i => i.TimingPoints).SingleAsync(i => i.AgentId == "p3-oval-dev");
        Assert.Equal(TimingSystem.MyLaps_P3, oval.TimingSystem);
        Assert.Equal(AgentStatus.Active, oval.AgentStatus);
        Assert.Equal(["oval-0", "oval-1", "oval-2", "oval-3"], oval.TimingPoints.Select(t => t.SystemId).Order());
        var facility = await facilities.Set<Facility>().SingleAsync(f => f.Name == "Dev Ice Oval");
        Assert.Equal(facility.Id, oval.Facility);
        var sport = await facilities.Set<FacilitySportAssignment>().SingleAsync(a => a.FacilityId == facility.Id);
        Assert.Equal(VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating, sport.Sport);
        Assert.Null(sport.ValidFromUtc);
        var segments = await facilities.Set<CourseSegment>().Include(s => s.Start)
            .Where(s => s.Revision.CourseLayout.FacilityId == facility.Id).ToListAsync();
        Assert.Equal(400, segments.Sum(s => s.Length));
        var finish = Assert.Single(segments, s => s.Start.Name == "Finish").Start.Id;
        var lap = await statistics.Set<StatisticsItem>().SingleAsync(i => i.Name == "Lap");
        Assert.True(await statistics.Set<SimpleStatisticsItemConfig>()
            .AnyAsync(c => c.StatisticsItemId == lap.Id && c.CoursePointStart == finish && c.CoursePointEnd == finish));
        var skating = await statistics.Set<SimpleStatisticsItemConfig>().Include(c => c.StatisticsItem)
            .Where(c => c.StatisticsItem.Sport == VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating).ToListAsync();
        Assert.Equal([500f, 1000f, 1500f, 3000f, 5000f], skating.Select(c => c.StatisticsItem.Distance).Order());
        Assert.All(skating, c => Assert.Equal(finish, c.CoursePointEnd));
        Assert.All(skating, c => Assert.Equal(c.StatisticsItem.Name, c.StatisticsItem.HallOfFameCategory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BootstrapWorker_WithExistingFacilityUsesCourseLayoutOnlyForNewLap(bool legacyLapExists)
    {
        await using var database = await BootstrapDatabase.CreateAsync();
        // The real worker keeps the existing layout and performs all Statistics seeding, twice.
        await database.SeedExistingFacilityAsync(legacyLapExists);
        await RunWorkerAsync(database.Services);
        var firstCounts = await database.ReadCountsAsync();
        await RunWorkerAsync(database.Services);
        Assert.Equal(firstCounts, await database.ReadCountsAsync());

        var items = (await database.ReadStatisticsItemsAsync())
            .Where(item => item.Sport != VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating).ToList();
        Assert.Equal(7, items.Count);
        var lap = Assert.Single(items, item => item.Name == "Lap");
        Assert.Equal(legacyLapExists ? StatisticsDistanceMode.Fixed : StatisticsDistanceMode.CourseLayout, lap.DistanceMode);
        Assert.Equal(legacyLapExists ? 333 : 0, lap.Distance);
        foreach (var metres in new[] { 200, 250, 500, 1000, 3000, 4000 })
        {
            var item = Assert.Single(items, item => item.Name == $"{metres}m");
            Assert.Equal(StatisticsDistanceMode.Fixed, item.DistanceMode);
            Assert.Equal(metres, item.Distance);
        }
    }

    [Fact]
    public async Task BootstrapWorker_FindsARenamedLapByItsDistanceMode()
    {
        await using var database = await BootstrapDatabase.CreateAsync();
        await database.SeedExistingFacilityAsync(legacyLapExists: false, renamedLap: "Runde");
        await using (var scope = database.Services.CreateAsyncScope())
        {
            // An unrelated course-layout item with a lower ID and no Sola configuration must not replace Sola's lap.
            var statistics = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            statistics.Add(new StatisticsItem { Id = Guid.Parse("00000000-0000-0000-0000-000000000001"), Name = "Other lap",
                DistanceMode = StatisticsDistanceMode.CourseLayout });
            await statistics.SaveChangesAsync();
        }
        await RunWorkerAsync(database.Services);

        var items = (await database.ReadStatisticsItemsAsync())
            .Where(item => item.Sport != VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating).ToList();
        Assert.Equal(8, items.Count);
        Assert.DoesNotContain(items, item => item.Name == "Lap");
        Assert.Equal(["Other lap", "Runde"], items.Where(item => item.DistanceMode == StatisticsDistanceMode.CourseLayout)
            .Select(item => item.Name).Order().ToArray());
        await using var read = database.Services.CreateAsyncScope();
        Assert.False(await read.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<StatisticsItemConfig>()
            .AnyAsync(config => config.StatisticsItem.Name == "Other lap"));
    }

    [Fact]
    public async Task BootstrapWorker_SeedsSeparateDatabasesConcurrently()
    {
        // The worker used to add shared static entities, so seedings in the same process shared ids, relations and
        // lists; in CI, saving then failed with a concurrency exception.
        for (var round = 0; round < 20; round++)
        {
            var databases = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => BootstrapDatabase.CreateAsync()));
            try
            {
                await Task.WhenAll(databases.Select(database => Task.Run(() => RunWorkerAsync(database.Services))));
                foreach (var database in databases)
                {
                    var counts = await database.ReadCountsAsync();
                    Assert.Equal(2, counts.Installations);
                    Assert.Equal(9, counts.TimingPoints);
                }
            }
            finally
            {
                foreach (var database in databases) await database.DisposeAsync();
            }
        }
    }

    private static async Task RunWorkerAsync(IServiceProvider services)
    {
        var lifetime = new TestHostApplicationLifetime();
        var worker = new global::Worker(services, lifetime);
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!;
        Assert.True(lifetime.StopRequested);
    }

    private sealed class BootstrapDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection timingConnection;
        private readonly SqliteConnection facilityConnection;
        private readonly SqliteConnection statisticsConnection;
        private readonly SqliteConnection displaysConnection;
        private readonly SqliteConnection challengesConnection;
        private readonly ServiceProvider services;

        private BootstrapDatabase(SqliteConnection timingConnection, SqliteConnection facilityConnection, SqliteConnection statisticsConnection,
            SqliteConnection displaysConnection, SqliteConnection challengesConnection, ServiceProvider services)
        {
            this.timingConnection = timingConnection;
            this.facilityConnection = facilityConnection;
            this.statisticsConnection = statisticsConnection;
            this.displaysConnection = displaysConnection;
            this.challengesConnection = challengesConnection;
            this.services = services;
        }

        public IServiceProvider Services => services;

        public static async Task<BootstrapDatabase> CreateAsync()
        {
            var timingConnection = await OpenConnectionAsync();
            var facilityConnection = await OpenConnectionAsync();
            var statisticsConnection = await OpenConnectionAsync();
            var displaysConnection = await OpenConnectionAsync();
            var challengesConnection = await OpenConnectionAsync();
            // The slug column uses PostgreSQL's "C" collation; SQLite needs an ordinal stand-in to create the table.
            displaysConnection.CreateCollation("C", string.CompareOrdinal);

            var timingOptions = new DbContextOptionsBuilder<TimingDbContext>().UseSqlite(timingConnection).Options;
            var facilityOptions = new DbContextOptionsBuilder<FacilityDbContext>().UseSqlite(facilityConnection).Options;
            // Match the production column naming used by the public-profile partial index.
            // This bootstrap fixture still tests seeding only, not PostgreSQL query behavior.
            var statisticsOptions = new DbContextOptionsBuilder<StatisticsDbContext>()
                .UseSqlite(statisticsConnection).UseSnakeCaseNamingConvention().Options;
            var displaysOptions = new DbContextOptionsBuilder<DisplaysDbContext>()
                .UseSqlite(displaysConnection).UseSnakeCaseNamingConvention().Options;
            var challengesOptions = new DbContextOptionsBuilder<ChallengesDbContext>()
                .UseSqlite(challengesConnection).UseSnakeCaseNamingConvention().Options;

            await using (var context = new TimingDbContext(timingOptions)) await context.Database.EnsureCreatedAsync();
            await using (var context = new FacilityDbContext(facilityOptions)) await context.Database.EnsureCreatedAsync();
            await using (var context = new StatisticsDbContext(statisticsOptions)) await context.Database.EnsureCreatedAsync();
            await using (var context = new DisplaysDbContext(displaysOptions)) await context.Database.EnsureCreatedAsync();
            await using (var context = new ChallengesDbContext(challengesOptions)) await context.Database.EnsureCreatedAsync();

            var serviceCollection = new ServiceCollection();
            serviceCollection.AddDbContext<TimingDbContext>(options => options.UseSqlite(timingConnection));
            serviceCollection.AddDbContext<FacilityDbContext>(options => options.UseSqlite(facilityConnection));
            serviceCollection.AddDbContext<StatisticsDbContext>(options =>
                options.UseSqlite(statisticsConnection).UseSnakeCaseNamingConvention());
            serviceCollection.AddDbContext<DisplaysDbContext>(options =>
                options.UseSqlite(displaysConnection).UseSnakeCaseNamingConvention());
            serviceCollection.AddDbContext<ChallengesDbContext>(options =>
                options.UseSqlite(challengesConnection).UseSnakeCaseNamingConvention());

            return new BootstrapDatabase(timingConnection, facilityConnection, statisticsConnection, displaysConnection, challengesConnection,
                serviceCollection.BuildServiceProvider());
        }

        public async Task SeedExistingFacilityAsync(bool legacyLapExists, string? renamedLap = null)
        {
            await using var scope = services.CreateAsyncScope();
            var facilities = scope.ServiceProvider.GetRequiredService<FacilityDbContext>();
            var points = new[] { "Finish", "200m", "Green", "100m", "Red" }
                .Select(name => new CoursePoint { Id = Guid.NewGuid(), Name = name }).ToArray();
            var facilityId = Guid.NewGuid();
            facilities.Add(new Facility
            {
                Id = facilityId,
                Name = "Sola Arena",
                Layouts = [new CourseLayout
                {
                    Assignments = [new FacilityLayoutAssignment { FacilityId = facilityId }],
                    Revisions = [new CourseLayoutRevision
                    {
                        Segments = points.Select((point, index) => new CourseSegment
                        {
                            Start = point, End = points[(index + 1) % points.Length], Order = index, Length = 50
                        }).ToList()
                    }]
                }]
            });
            await facilities.SaveChangesAsync();
            if (legacyLapExists)
            {
                var statistics = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
                statistics.Add(new SimpleStatisticsItemConfig
                {
                    StatisticsItem = new StatisticsItem { Name = "Lap", Distance = 333 },
                    CoursePointStart = points[0].Id, CoursePointEnd = points[0].Id
                });
                await statistics.SaveChangesAsync();
            }
            if (renamedLap is not null)
            {
                var statistics = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
                statistics.Add(new SimpleStatisticsItemConfig
                {
                    StatisticsItem = new StatisticsItem { Name = renamedLap, DistanceMode = StatisticsDistanceMode.CourseLayout },
                    CoursePointStart = points[0].Id, CoursePointEnd = points[0].Id
                });
                await statistics.SaveChangesAsync();
            }
        }

        public async Task<List<StatisticsItem>> ReadStatisticsItemsAsync()
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>()
                .Set<StatisticsItem>().AsNoTracking().ToListAsync();
        }

        public async Task<SeedCounts> ReadCountsAsync()
        {
            await using var scope = services.CreateAsyncScope();
            var timing = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
            var facilities = scope.ServiceProvider.GetRequiredService<FacilityDbContext>();
            var statistics = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var displays = scope.ServiceProvider.GetRequiredService<DisplaysDbContext>();
            return new SeedCounts(
                await timing.Set<Installation>().CountAsync(),
                await timing.Set<TimingPoint>().CountAsync(),
                await facilities.Set<Facility>().CountAsync(),
                await facilities.Set<CourseSegment>().CountAsync(),
                await statistics.Set<StatisticsItem>().CountAsync(),
                await statistics.Set<SimpleStatisticsItemConfig>().CountAsync() + await statistics.Set<MultiStatisticsItemConfig>().CountAsync(),
                await displays.Set<Display>().CountAsync(),
                await scope.ServiceProvider.GetRequiredService<ChallengesDbContext>().Challenges.CountAsync());
        }

        public async ValueTask DisposeAsync()
        {
            await services.DisposeAsync();
            await timingConnection.DisposeAsync();
            await facilityConnection.DisposeAsync();
            await statisticsConnection.DisposeAsync();
            await displaysConnection.DisposeAsync();
            await challengesConnection.DisposeAsync();
        }

        private static async Task<SqliteConnection> OpenConnectionAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            return connection;
        }
    }

    private sealed class TestHostApplicationLifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource started = new();
        private readonly CancellationTokenSource stopping = new();
        private readonly CancellationTokenSource stopped = new();

        public CancellationToken ApplicationStarted => started.Token;
        public CancellationToken ApplicationStopping => stopping.Token;
        public CancellationToken ApplicationStopped => stopped.Token;
        public bool StopRequested { get; private set; }

        public void StopApplication()
        {
            StopRequested = true;
            stopping.Cancel();
            stopped.Cancel();
        }
    }

    private sealed record SeedCounts(int Installations, int TimingPoints, int Facilities, int CourseSegments, int StatisticsItems, int StatisticsConfigs, int Displays, int Challenges);
}

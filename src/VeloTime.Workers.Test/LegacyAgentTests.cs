using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Control;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Legacy;
using VeloTime.Agent.Model;
using VeloTime.Agent.Replay;
using VeloTime.Agent.Service;
using VeloTime.Agent.Storage;
using VeloTime.TestSupport;

namespace VeloTime.Workers.Test;

public sealed class LegacyAgentTests
{
    private static readonly DateTime T0 = new(2022, 3, 14, 18, 0, 0, DateTimeKind.Utc);
    private const string Slug = "sola-arena";

    private static readonly LegacyTrack Track = new(Slug, "Sola Arena",
        [new(0, "Finish", 250), new(1, "200m", 50), new(2, "100m", 150), new(3, "Red", 235), new(4, "Green", 110)], T0);

    private static LegacyPassingRow Row(long id, double minutes, int loop = 0, string chip = "106187718", string system = "Mylaps_X2") =>
        new(id, T0.AddMinutes(minutes), system, chip, loop);

    private static (LegacyPassingSource Source, FakeStore Store) Create(DateTime? cutover = null, int pageSize = 2, bool withTrack = true)
    {
        var store = new FakeStore();
        var source = new LegacyPassingSource(store, Options.Create(new LegacyOptions { TrackSlug = Slug, PageSize = pageSize, CutoverUtc = cutover }));
        if (withTrack) source.SetTrack(Track);
        return (source, store);
    }

    private static async Task<List<PassingReplayItem>> ReadAll(LegacyPassingSource source, PassingReplayRange range)
    {
        var items = new List<PassingReplayItem>();
        await foreach (var item in source.ReadAsync(range, CancellationToken.None)) items.Add(item);
        return items;
    }

    [Fact]
    public void Map_X2Row_IsAProChipPassingOnTheLoopNumber()
    {
        var item = LegacyPassingMapper.Map(Row(42, 1.5, loop: 3), Slug);

        var passing = Assert.IsType<Passing>(item.Passing);
        Assert.Equal((TransponderTypes.MylapsProChip, "106187718", "3", T0.AddMinutes(1.5), "42"),
            (passing.TransponderType, passing.TransponderId, passing.LoopId, passing.Time, passing.HardwarePassingId));
        Assert.Equal(DateTimeKind.Utc, passing.Time.Kind);
        Assert.False(passing.LowBattery || passing.LowStrength || passing.LowHits);
        Assert.Null(passing.Strength);
        Assert.Null(passing.Hits);
    }

    [Fact]
    public void Map_PassingIdIsFixed_AndIgnoresTheV1RowId()
    {
        // Pinned: changing the agent type, the parts or their encoding would make every re-run a Timing conflict.
        var expected = LegacyPassingMapper.CreateId(Slug, "0", "106187718", T0);
        Assert.Equal(new Guid("fd992b6d-36f9-569b-9293-e51ff408ceb1"), expected);
        Assert.Equal(expected, LegacyPassingMapper.Map(Row(1, 0), Slug).Passing!.Id);
        Assert.Equal(expected, LegacyPassingMapper.Map(Row(999, 0), Slug).Passing!.Id);
        Assert.NotEqual(expected, LegacyPassingMapper.Map(Row(1, 0, loop: 1), Slug).Passing!.Id);
        Assert.NotEqual(expected, LegacyPassingMapper.Map(Row(1, 0, chip: "106187719"), Slug).Passing!.Id);
        Assert.NotEqual(expected, LegacyPassingMapper.Map(Row(1, 1e-6), Slug).Passing!.Id);
    }

    [Fact]
    public void Map_OtherTimingSystem_IsRejected()
    {
        var item = LegacyPassingMapper.Map(Row(1, 0, system: "Mylaps_P3"), Slug);

        Assert.True(item.IsRejected);
        Assert.Equal("Unsupported v1 timing system Mylaps_P3", item.RejectReason);
    }

    [Fact]
    public void Describe_IsNullUntilTheTrackIsRead_ThenUnlimitedFromTheOldestPassing()
    {
        var (source, _) = Create(withTrack: false);
        var changed = 0;
        source.CapabilityChanged += (_, _) => changed++;
        Assert.Null(source.Describe());

        source.SetTrack(Track);

        Assert.Equal(new PassingReplayCapability(PassingReplayModes.Source, T0, null, true), source.Describe());
        Assert.Equal(1, changed);
        Assert.True(source.ReadsInTimeOrder);
    }

    [Fact]
    public async Task Read_BeforeTheTrackIsRead_IsSourceUnavailable()
    {
        var (source, _) = Create(withTrack: false);

        await Assert.ThrowsAsync<PassingReplaySourceUnavailableException>(() => ReadAll(source, new(T0, T0.AddHours(1), null)));
    }

    [Fact]
    public async Task Read_PagesByTimeAndIdUntilAShortPage()
    {
        var (source, store) = Create(pageSize: 2);
        store.Rows = [Row(1, 0), Row(2, 0, loop: 1), Row(3, 1), Row(4, 2), Row(5, 3)];

        var items = await ReadAll(source, new(T0, T0.AddHours(1), null));

        Assert.Equal(["1", "2", "3", "4", "5"], items.Select(i => i.Passing!.HardwarePassingId));
        Assert.Equal([null, new LegacyKeyset(T0, 2), new LegacyKeyset(T0.AddMinutes(2), 4)], store.Calls.Select(c => c.After));
        Assert.All(store.Calls, c => Assert.Equal((Slug, T0, T0.AddHours(1), 2), (c.Slug, c.From, c.To, c.Limit)));
    }

    [Fact]
    public async Task Read_StopsAtTheCutover()
    {
        var cutover = T0.AddMinutes(2);
        var (source, store) = Create(cutover: cutover, pageSize: 10);
        store.Rows = [Row(1, 0), Row(2, 1), Row(3, 2), Row(4, 3)];

        var items = await ReadAll(source, new(T0, T0.AddHours(1), null));

        Assert.Equal(["1", "2"], items.Select(i => i.Passing!.HardwarePassingId));
        Assert.Equal(cutover, Assert.Single(store.Calls).To);
    }

    [Fact]
    public async Task Read_RangeFromTheCutoverOn_ReadsNothing()
    {
        var (source, store) = Create(cutover: T0);
        store.Rows = [Row(1, 1)];

        Assert.Empty(await ReadAll(source, new(T0, T0.AddHours(1), null)));
        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task Read_LoopFilter_PassesLoopNumbers_AndUnknownLoopsMatchNothing()
    {
        var (source, store) = Create(pageSize: 10);
        store.Rows = [Row(1, 0, loop: 0), Row(2, 1, loop: 3)];

        var filtered = await ReadAll(source, new(T0, T0.AddHours(1), ["3", "3", "x2-loop"]));
        Assert.Equal(["2"], filtered.Select(i => i.Passing!.HardwarePassingId));
        Assert.Equal([3], store.Calls[^1].Loops!);

        store.Calls.Clear();
        Assert.Empty(await ReadAll(source, new(T0, T0.AddHours(1), ["x2-loop"])));
        Assert.Empty(store.Calls);
    }

    [Fact]
    public void Layout_SendsOneSystemWithEveryLoop()
    {
        var layout = LegacyStartupWorker.Layout(Track with { Loops = [new(0, "Finish", 250), new(4, null, 110)] }, Slug);

        var system = Assert.Single(layout.Systems);
        Assert.Equal((Slug, "VeloTimer v1: Sola Arena", true), (system.SystemId, system.Description, system.IsActive));
        Assert.Equal([("0", "Finish", 0, Slug), ("4", "Loop 4", 1, Slug)],
            system.Loops.Select(l => (l.LoopId, l.Name, l.Order, l.SystemId)));
    }

    [Fact]
    public void IsUnavailable_ConnectionFailures_ButNotSqlErrors()
    {
        Assert.True(NpgsqlLegacyPassingStore.IsUnavailable(new NpgsqlException("down", new System.Net.Sockets.SocketException())));
        Assert.True(NpgsqlLegacyPassingStore.IsUnavailable(new TimeoutException()));
        Assert.False(NpgsqlLegacyPassingStore.IsUnavailable(new PostgresException("relation does not exist", "ERROR", "ERROR", "42P01")));
        Assert.False(NpgsqlLegacyPassingStore.IsUnavailable(new InvalidOperationException()));
    }

    [Fact]
    public async Task SourceReplay_ThroughTheAgentLibrary_PublishesV1PassingsAndCountsRejects()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var (bus, recorder) = WorkerHandlerTests.RecordingMessageBus.Create();
        var (source, store) = Create(pageSize: 2);
        store.Rows = [Row(1, 0), Row(2, 1, system: "Mylaps_P3"), Row(3, 2, loop: 4), Row(4, 3)];
        var services = new ServiceCollection();
        services.AddMetrics();
        services.AddLogging();
        services.AddDbContextFactory<AgentDbContext>(o => o.UseSqlite(connection));
        services.AddSingleton(bus);
        services.AddSingleton<VeloTime.Agent.Metrics>();
        services.AddScoped<MessagingService>();
        services.AddSingleton(Options.Create(new ReplayOptions
        {
            AgentStoreEnabled = false, ChunkSize = 2, ChunkPause = TimeSpan.Zero, ProgressInterval = TimeSpan.Zero
        }));
        services.AddSingleton<AgentStoreReplayCapabilityProvider>();
        services.AddSingleton<SourceReplayCapabilityProvider>();
        services.AddSingleton<IPassingReplaySource>(source);
        services.AddSingleton<IOutboxBacklog>(new AgentReplayTests.FakeBacklog());
        services.AddSingleton<AgentPauseState>();
        services.AddSingleton<PassingReplayService>();
        await using var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<AgentDbContext>().Database.EnsureCreated();
        var replays = provider.GetRequiredService<PassingReplayService>();
        // Years back, past any AgentStore limit: the legacy source has none.
        var command = new ReplayPassingsCommandV1(Guid.NewGuid(), "velotimer-v1", PassingReplayModes.Source,
            T0, T0.AddYears(4), null, DateTime.UtcNow.AddMinutes(15));

        await replays.RunAsync((await replays.AcceptAsync(command, CancellationToken.None))!, CancellationToken.None);

        var published = recorder.Published.Select(m => m.Payload).OfType<PassingObservedV1>().ToList();
        Assert.Equal(["0", "4", "0"], published.Select(p => p.LoopId));
        Assert.All(published, p => Assert.Equal(TransponderTypes.MylapsProChip, p.TransponderType));
        var last = recorder.Published.Select(m => m.Payload).OfType<PassingReplayStatusV1>().Last(s => s.RequestId == command.RequestId);
        Assert.Equal((PassingReplayStates.Completed, 3, 3, 1), (last.State, last.Read, last.Published, last.Rejected));
    }

    [Fact]
    public void Defaults_BindToBulkReplaySettings_AndYieldToOtherSources()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(LegacyDefaults.Settings)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Legacy:TrackSlug"] = "other" })
            .Build();

        var replay = configuration.GetSection(ReplayOptions.Section).Get<ReplayOptions>()!;
        var legacy = configuration.GetSection(LegacyOptions.Section).Get<LegacyOptions>()!;
        Assert.Equal((false, 500, TimeSpan.FromMilliseconds(100), TimeSpan.FromDays(1)),
            (replay.AgentStoreEnabled, replay.ChunkSize, replay.ChunkPause, replay.SourceMaxDuration));
        Assert.Equal(("other", 1000, (DateTime?)null), (legacy.TrackSlug, legacy.PageSize, legacy.CutoverUtc));
    }

    internal sealed class FakeStore : ILegacyPassingStore
    {
        public List<LegacyPassingRow> Rows { get; set; } = [];
        public List<(string Slug, DateTime From, DateTime To, IReadOnlyCollection<int>? Loops, LegacyKeyset? After, int Limit)> Calls { get; } = [];

        public Task<LegacyTrack?> ReadTrackAsync(string trackSlug, CancellationToken cancellationToken) =>
            Task.FromResult<LegacyTrack?>(trackSlug == Slug ? Track : null);

        public Task<IReadOnlyList<LegacyPassingRow>> ReadPageAsync(string trackSlug, DateTime fromUtc, DateTime toUtc,
            IReadOnlyCollection<int>? loopIds, LegacyKeyset? after, int limit, CancellationToken cancellationToken)
        {
            Calls.Add((trackSlug, fromUtc, toUtc, loopIds, after, limit));
            IReadOnlyList<LegacyPassingRow> page = Rows
                .Where(r => r.TimeUtc >= fromUtc && r.TimeUtc < toUtc)
                .Where(r => loopIds is null || loopIds.Contains(r.LoopId))
                .OrderBy(r => r.TimeUtc).ThenBy(r => r.Id)
                .Where(r => after is not { } a || r.TimeUtc > a.TimeUtc || (r.TimeUtc == a.TimeUtc && r.Id > a.Id))
                .Take(limit).ToList();
            return Task.FromResult(page);
        }
    }
}

/// <summary>The SQL against a real PostgreSQL database with the v1 tables the agent reads.</summary>
public sealed class LegacyPassingStorePostgreSqlTests : IAsyncLifetime
{
    private static readonly DateTime T0 = new(2023, 5, 1, 17, 0, 0, DateTimeKind.Utc);
    private readonly string databaseName = $"legacy_v1_{Guid.NewGuid():N}";
    private string adminConnection = "";
    private NpgsqlDataSource? dataSource;

    public async Task InitializeAsync()
    {
        adminConnection = IntegrationEnvironment.Get("VELOTIME_TEST_OUTBOX_POSTGRES") ?? "";
        if (string.IsNullOrWhiteSpace(adminConnection)) return;
        await using (var admin = new NpgsqlConnection(adminConnection))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {databaseName}", admin);
            await create.ExecuteNonQueryAsync();
        }
        dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(adminConnection) { Database = databaseName }.ConnectionString);
        // The v1 schema as on master, reduced to the columns the agent reads.
        await using var command = dataSource.CreateCommand("""
            CREATE SCHEMA velotimer;
            CREATE TABLE velotimer.track (id bigserial PRIMARY KEY, name text, length double precision NOT NULL, slug text NOT NULL UNIQUE);
            CREATE TABLE velotimer.timing_loop (id bigserial PRIMARY KEY, track_id bigint NOT NULL REFERENCES velotimer.track(id),
                loop_id integer NOT NULL, distance double precision NOT NULL, description text, UNIQUE (track_id, loop_id));
            CREATE TABLE velotimer.transponder (id bigserial PRIMARY KEY, label text, system_id text, timing_system text NOT NULL);
            CREATE TABLE velotimer.passing (id bigserial PRIMARY KEY, time timestamptz NOT NULL,
                transponder_id bigint NOT NULL REFERENCES velotimer.transponder(id), loop_id bigint NOT NULL REFERENCES velotimer.timing_loop(id),
                source_id text NOT NULL, UNIQUE (time, transponder_id, loop_id));
            INSERT INTO velotimer.track (id, name, length, slug) VALUES (1, 'Sola Arena', 250, 'sola-arena'), (2, 'Other', 333, 'other');
            INSERT INTO velotimer.timing_loop (id, track_id, loop_id, distance, description) VALUES
                (10, 1, 1, 50, '200m'), (11, 1, 0, 250, 'Finish'), (12, 2, 0, 333, 'Finish');
            INSERT INTO velotimer.transponder (id, system_id, timing_system) VALUES (100, '106187718', 'Mylaps_X2'), (101, '1234', 'Mylaps_X2');
            INSERT INTO velotimer.passing (id, time, transponder_id, loop_id, source_id) VALUES
                (1003, '2023-05-01 17:00:00+00', 101, 11, 'a'),
                (1001, '2023-05-01 17:00:00+00', 100, 11, 'b'),
                (1002, '2023-05-01 17:00:10.123456+00', 100, 10, 'c'),
                (1004, '2023-05-01 17:01:00+00', 100, 11, 'd'),
                (1005, '2023-05-01 16:59:00+00', 100, 12, 'other track'),
                (1006, '2023-05-01 18:00:00+00', 100, 11, 'past the range');
            """);
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (dataSource is null) return;
        await dataSource.DisposeAsync();
        await using var admin = new NpgsqlConnection(adminConnection);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE {databaseName} WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }

    [PostgreSqlOutboxFact]
    public async Task ReadTrack_ReturnsLoopsInOrderAndTheOldestPassingOfThatTrack()
    {
        var track = await new NpgsqlLegacyPassingStore(dataSource!).ReadTrackAsync("sola-arena", CancellationToken.None);

        Assert.NotNull(track);
        Assert.Equal(("sola-arena", "Sola Arena", T0), (track.Slug, track.Name, track.OldestPassingUtc));
        Assert.Equal([new LegacyLoop(0, "Finish", 250), new LegacyLoop(1, "200m", 50)], track.Loops);
        Assert.Null(await new NpgsqlLegacyPassingStore(dataSource!).ReadTrackAsync("nope", CancellationToken.None));
    }

    [PostgreSqlOutboxFact]
    public async Task ReadPage_KeysetPagesTheTrackInTimeThenIdOrder()
    {
        var store = new NpgsqlLegacyPassingStore(dataSource!);
        var to = T0.AddHours(1);

        var first = await store.ReadPageAsync("sola-arena", T0, to, null, null, 2, CancellationToken.None);
        var second = await store.ReadPageAsync("sola-arena", T0, to, null, new LegacyKeyset(first[^1].TimeUtc, first[^1].Id), 2, CancellationToken.None);

        Assert.Equal([1001L, 1003L], first.Select(r => r.Id));
        Assert.Equal([1002L, 1004L], second.Select(r => r.Id));
        Assert.Equal(new LegacyPassingRow(1002, T0.AddSeconds(10).AddTicks(1234560), "Mylaps_X2", "106187718", 1), second[0]);
        Assert.Equal(DateTimeKind.Utc, second[0].TimeUtc.Kind);
        Assert.Equal([1002L], (await store.ReadPageAsync("sola-arena", T0, to, [1], null, 10, CancellationToken.None)).Select(r => r.Id));
    }

    [Fact]
    public async Task UnreachableDatabase_IsSourceUnavailable()
    {
        await using var unreachable = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=velotimer;Username=x;Password=x;Timeout=2");
        var store = new NpgsqlLegacyPassingStore(unreachable);

        await Assert.ThrowsAsync<PassingReplaySourceUnavailableException>(() =>
            store.ReadPageAsync("sola-arena", T0, T0.AddHours(1), null, null, 10, CancellationToken.None));
    }
}

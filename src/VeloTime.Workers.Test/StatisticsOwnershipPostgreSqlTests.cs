using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Interface.Messages;
using VeloTime.TestSupport;

namespace VeloTime.Workers.Test;

public sealed class PostgreSqlStatisticsFactAttribute : FactAttribute
{
    public PostgreSqlStatisticsFactAttribute()
    {
        if (IntegrationEnvironment.IsMissing("VELOTIME_TEST_STATISTICS_POSTGRES"))
            Skip = "Set VELOTIME_TEST_STATISTICS_POSTGRES to run PostgreSQL statistics ownership tests.";
    }
}

public sealed class StatisticsOwnershipPostgreSqlTests : IAsyncLifetime
{
    private readonly string databaseName = $"statistics_ownership_{Guid.NewGuid():N}";
    private readonly Guid configId = Guid.NewGuid();
    private readonly Guid itemId = Guid.NewGuid();
    private int itemKey;
    private int configKey;
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private string connectionString = "";
    private string adminConnectionString = "";

    public async Task InitializeAsync()
    {
        adminConnectionString = IntegrationEnvironment.Get("VELOTIME_TEST_STATISTICS_POSTGRES") ?? "";
        if (string.IsNullOrWhiteSpace(adminConnectionString)) return;
        await ExecuteAsync(adminConnectionString, $"CREATE DATABASE \"{databaseName}\"");
        connectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = databaseName }.ConnectionString;
        await using var storage = CreateStorage();
        await storage.Database.EnsureCreatedAsync();
        storage.Add(new SimpleStatisticsItemConfig
        {
            Id = configId, StatisticsItemId = itemId,
            StatisticsItem = new StatisticsItem { Id = itemId, Name = "Lap", Distance = 100 }
        });
        await storage.SaveChangesAsync();
        var config = await storage.Set<SimpleStatisticsItemConfig>().Include(c => c.StatisticsItem).SingleAsync();
        (itemKey, configKey) = (config.StatisticsItem.Key, config.Key);
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
            await ExecuteAsync(adminConnectionString, $"DROP DATABASE \"{databaseName}\" WITH (FORCE)");
    }

    [PostgreSqlStatisticsFact]
    public async Task ConcurrentTranspondersCreateOneProfileWithoutOverwritingSettings()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ownerId = Guid.NewGuid();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readCount = 0;
        var reader = new DelegateReader(async (transponderId, cancellationToken) =>
        {
            if (Interlocked.Increment(ref readCount) == 2) bothRead.SetResult();
            await bothRead.Task.WaitAsync(cancellationToken);
            return [Owner(transponderId, ownerId)];
        });
        await using var first = CreateStorage();
        await using var second = CreateStorage();
        await Task.WhenAll(CreateAsync(first, reader, firstId, timeout.Token), CreateAsync(second, reader, secondId, timeout.Token));

        await using var verify = CreateStorage();
        var profile = Assert.Single(await verify.Set<StatsProfile>().ToListAsync(timeout.Token));
        Assert.Equal(ownerId, profile.UserId);
        Assert.Equal($"Rider {ownerId:D}", profile.ProfileName);
        Assert.True(profile.IsPublic);
        Assert.Equal(2, await verify.Set<StatisticsEntry>().CountAsync(entry => entry.StatsProfileUserId == ownerId, timeout.Token));

        profile.ProfileName = "Custom name";
        profile.IsPublic = false;
        await verify.SaveChangesAsync(timeout.Token);
        // A later recompute assigns the same owner again without resetting the rider's profile settings.
        await using var again = CreateStorage();
        await CreateAsync(again, new DelegateReader((id, _) =>
            Task.FromResult<IReadOnlyList<TransponderOwnershipDTO>>([Owner(id, ownerId)])), firstId, timeout.Token);
        verify.ChangeTracker.Clear();
        profile = await verify.Set<StatsProfile>().SingleAsync(timeout.Token);
        Assert.Equal("Custom name", profile.ProfileName);
        Assert.False(profile.IsPublic);
    }

    [PostgreSqlStatisticsFact]
    public async Task ProfileEnsureWaitsForProcessorAndPreservesItsCommittedProfile()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ownerId = Guid.NewGuid();
        var transponderId = Guid.NewGuid();
        var gate = new ProfileSaveGate();
        await using var processorStorage = CreateStorage(gate);
        await using var apiStorage = CreateStorage();
        var reader = new DelegateReader((id, _) =>
            Task.FromResult<IReadOnlyList<TransponderOwnershipDTO>>([Owner(id, ownerId)]));
        var creation = CreateAsync(processorStorage, reader, transponderId, timeout.Token);
        try
        {
            await gate.Saved.Task.WaitAsync(timeout.Token);
            var ensure = new StatsProfileCreationService(apiStorage).EnsureAsync(ownerId, "Legacy name", false, timeout.Token);
            await WaitForAdvisoryWaitAsync(timeout.Token);
            gate.Release.TrySetResult();
            await creation;
            var (profile, created) = await ensure;
            Assert.False(created);
            Assert.Equal($"Rider {ownerId:D}", profile.ProfileName);
            Assert.True(profile.IsPublic);
            Assert.Single(await apiStorage.Set<StatsProfile>().AsNoTracking().ToListAsync(timeout.Token));
        }
        finally
        {
            gate.Release.TrySetResult();
            await creation;
        }
    }

    [PostgreSqlStatisticsFact]
    public async Task ProcessorWaitsForProfileEnsureAndPreservesItsCommittedSettings()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ownerId = Guid.NewGuid();
        var transponderId = Guid.NewGuid();
        var gate = new ProfileSaveGate();
        await using var apiStorage = CreateStorage(gate);
        await using var processorStorage = CreateStorage();
        var ensure = new StatsProfileCreationService(apiStorage).EnsureAsync(ownerId, "Private name", false, timeout.Token);
        try
        {
            await gate.Saved.Task.WaitAsync(timeout.Token);
            var reader = new DelegateReader((id, _) =>
                Task.FromResult<IReadOnlyList<TransponderOwnershipDTO>>([Owner(id, ownerId)]));
            var creation = CreateAsync(processorStorage, reader, transponderId, timeout.Token);
            await WaitForAdvisoryWaitAsync(timeout.Token);
            gate.Release.TrySetResult();
            Assert.True((await ensure).Created);
            await creation;
            var profile = Assert.Single(await processorStorage.Set<StatsProfile>().AsNoTracking().ToListAsync(timeout.Token));
            Assert.Equal("Private name", profile.ProfileName);
            Assert.False(profile.IsPublic);
            Assert.Equal(ownerId, (await processorStorage.Set<StatisticsEntry>().SingleAsync(timeout.Token)).StatsProfileUserId);
        }
        finally
        {
            gate.Release.TrySetResult();
            await ensure;
        }
    }

    [PostgreSqlStatisticsFact]
    public async Task ExplicitForeignKeyPreservesExistingMigrationModel()
    {
        await using var storage = CreateStorage();
        Assert.False(storage.Database.HasPendingModelChanges());
    }

    private async Task<IReadOnlyList<StatisticsEntry>> CreateAsync(StatisticsDbContext storage,
        ITransponderOwnershipReader reader, Guid transponderId, CancellationToken cancellationToken)
    {
        // The recompute's shape: transponder lock, derive, assign owners, save, commit.
        var service = new StatisticsOwnershipService(storage, reader);
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        await service.LockTransponderAsync(transponderId, cancellationToken);
        var entry = Entry(transponderId);
        storage.Add(entry);
        await service.ApplyOwnersAsync(transponderId, [entry], cancellationToken);
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return [entry];
    }

    private StatisticsEntry Entry(Guid transponderId) => new()
    {
        Id = Guid.NewGuid(), TransponderId = transponderId, StatisticsItemKey = itemKey, StatisticsItemConfigKey = configKey,
        TimeStart = Start, TimeEnd = Start.AddSeconds(10), Duration = TimeSpan.FromSeconds(10), Speed = 10,
        Facility = new() { Id = Guid.NewGuid() }
    };

    private static TransponderOwnershipDTO Owner(Guid transponderId, Guid ownerId) =>
        new(Guid.NewGuid(), transponderId, ownerId, new DateTimeOffset(Start), null);

    private static TransponderOwnershipChanged Change(Guid transponderId, Guid ownerId) =>
        new(Guid.NewGuid(), transponderId, [new(null, Owner(transponderId, ownerId))]);

    private StatisticsDbContext CreateStorage(IInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<StatisticsDbContext>().UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
        if (interceptor is not null) options.AddInterceptors(interceptor);
        return new(options.Options);
    }

    private sealed class ProfileSaveGate : SaveChangesInterceptor
    {
        internal TaskCompletionSource Saved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            Saved.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private async Task WaitForAdvisoryWaitAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        while (true)
        {
            await using var command = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'advisory')", connection);
            if (await command.ExecuteScalarAsync(cancellationToken) is true) return;
            await Task.Delay(20, cancellationToken);
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class DelegateReader(
        Func<Guid, CancellationToken, Task<IReadOnlyList<TransponderOwnershipDTO>>> read) : ITransponderOwnershipReader
    {
        public Task<IReadOnlyList<TransponderOwnershipDTO>> ReadAsync(Guid transponderId, CancellationToken cancellationToken) =>
            read(transponderId, cancellationToken);
    }
}

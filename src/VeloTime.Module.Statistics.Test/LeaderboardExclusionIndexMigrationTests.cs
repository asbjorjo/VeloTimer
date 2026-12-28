using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using VeloTime.Module.Statistics.Migrations;
using VeloTime.Module.Statistics.Storage;
using VeloTime.TestSupport;

namespace VeloTime.Module.Statistics.Test;

/// <summary>Leaderboards keep a valid index while one is replaced, wherever the migration Job stops.</summary>
public sealed class LeaderboardExclusionIndexMigrationTests
{
    private const string Table = """
        CREATE SCHEMA statistics;
        CREATE TABLE statistics.statistics_entry (id uuid PRIMARY KEY, statistics_item_key int NOT NULL, stats_profile_user_id uuid,
            facility_key smallint NOT NULL, duration interval NOT NULL, speed double precision NOT NULL, time_end timestamptz NOT NULL,
            is_valid boolean NOT NULL, derny_paced boolean NOT NULL, leaderboard_exclusion smallint NOT NULL DEFAULT 0);
        INSERT INTO statistics.statistics_entry SELECT md5(i::text)::uuid, 1, md5('r' || i % 9)::uuid, 1, i * interval '1 second', i, now(), true, false
            FROM generate_series(1, 500) i;
        """;

    public static TheoryData<string> Indexes => ["ix_statistics_entry_rider_best", "ix_statistics_entry_hall_of_fame_speed", "ix_statistics_entry_time_end_id"];

    private static Migration Create(string index) => index switch
    {
        "ix_statistics_entry_rider_best" => new LeaderboardExclusionRiderBestIndex(),
        "ix_statistics_entry_hall_of_fame_speed" => new LeaderboardExclusionSpeedIndex(),
        _ => new LeaderboardExclusionTimeIndex()
    };

    [StatisticsIndexPostgreSqlTheory]
    [MemberData(nameof(Indexes))]
    public async Task ARetryFromAnyInterruptedStateAlwaysLeavesAValidIndexUnderTheName(string index)
    {
        var adminString = IntegrationEnvironment.Get("VELOTIMER_PUBLIC_STATISTICS_POSTGRES")!;
        var database = "velotimer_index_test_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(adminString);
        await admin.OpenAsync();
        await Execute(admin, $"CREATE DATABASE \"{database}\"");
        var settings = new NpgsqlConnectionStringBuilder(adminString) { Database = database, Pooling = false };
        try
        {
            await using var connection = new NpgsqlConnection(settings.ConnectionString);
            await connection.OpenAsync();
            await using var db = new StatisticsDbContext(new DbContextOptionsBuilder<StatisticsDbContext>()
                .UseNpgsql(settings.ConnectionString).UseSnakeCaseNamingConvention().Options);
            var migration = Create(index);
            migration.ActiveProvider = db.Database.ProviderName!;
            var generator = db.GetService<IMigrationsSqlGenerator>();
            var up = generator.Generate(migration.UpOperations);
            var down = generator.Generate(migration.DownOperations);
            Assert.All(up.Concat(down), command => Assert.True(command.TransactionSuppressed));

            async Task Run(IEnumerable<MigrationCommand> commands)
            {
                foreach (var command in commands)
                {
                    await Execute(connection, command.CommandText);
                    Assert.True(await Valid(connection, index), command.CommandText);
                }
            }

            await Execute(connection, Table);
            await Execute(connection, $"CREATE INDEX {index} ON statistics.statistics_entry (time_end)");
            // Stopped between any two steps, then run from the start.
            for (var steps = 0; steps <= up.Count; steps++)
            {
                await Run(up.Take(steps));
                await Run(up);
                Assert.Equal([index], await Names(connection));
                Assert.Contains("leaderboard_exclusion", await Definition(connection, index));
                await Run(down);
                Assert.DoesNotContain("leaderboard_exclusion", await Definition(connection, index));
            }

            // Stopped while the last step waits for an open transaction: the replaced index is left invalid.
            await Run(up.SkipLast(1));
            await using (var reader = new NpgsqlConnection(settings.ConnectionString))
            {
                await reader.OpenAsync();
                await using var open = await reader.BeginTransactionAsync();
                await Execute(reader, "SELECT count(*) FROM statistics.statistics_entry");
                await Execute(connection, "SET statement_timeout = '500ms'");
                await Assert.ThrowsAsync<PostgresException>(() => Execute(connection, up[^1].CommandText));
                await Execute(connection, "RESET statement_timeout");
            }
            Assert.False(await Valid(connection, index + "_old"));
            await Run(up);
            Assert.Equal([index], await Names(connection));
        }
        finally { await Execute(admin, $"DROP DATABASE \"{database}\" WITH (FORCE)"); }
    }

    private static async Task Execute(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<bool> Valid(NpgsqlConnection connection, string index)
    {
        await using var command = new NpgsqlCommand("SELECT indisvalid FROM pg_index WHERE indexrelid = to_regclass(@name)", connection);
        command.Parameters.AddWithValue("name", "statistics." + index);
        return await command.ExecuteScalarAsync() is true;
    }

    private static async Task<string> Definition(NpgsqlConnection connection, string index)
    {
        await using var command = new NpgsqlCommand("SELECT pg_get_indexdef(to_regclass(@name))", connection);
        command.Parameters.AddWithValue("name", "statistics." + index);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<List<string>> Names(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand(
            "SELECT indexname::text FROM pg_indexes WHERE schemaname = 'statistics' AND indexname LIKE 'ix_%' ORDER BY 1", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }
}

public sealed class StatisticsIndexPostgreSqlTheoryAttribute : TheoryAttribute
{
    public StatisticsIndexPostgreSqlTheoryAttribute()
    {
        if (IntegrationEnvironment.IsMissing("VELOTIMER_PUBLIC_STATISTICS_POSTGRES"))
            Skip = "Requires disposable PostgreSQL via VELOTIMER_PUBLIC_STATISTICS_POSTGRES; SQLite cannot validate concurrent indexes.";
    }
}
